using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunicationProject.Data;
using CommunicationProject.Models;
using CommunicationProject.Services.Muxes;
using CommunicationProject.ViewModels;
using Microsoft.EntityFrameworkCore;
using CommunicationProject.Strategies.Capacity;


namespace CommunicationProject.Services.Muxes.Import;

public sealed partial class ExcelMuxInstallationImportService
{
    private readonly CommunicationDbContext _context;

    private readonly IStmInventoryFactory _inventoryFactory;

    public ExcelMuxInstallationImportService(
        CommunicationDbContext context,
        IStmInventoryFactory inventoryFactory)
    {
        _context = context;
        _inventoryFactory = inventoryFactory;
    }

    public async Task<MuxInstallationTable> ImportAsync(
        ExcelFileUploadItemViewModel file,
        Guid muxTypeId,
        CancellationToken ct = default)
    {
        var table = ExcelMuxInstallationParser.Parse(file);

        // Identify the site even for rows whose STM is "not found".
        var siteCodes = new List<string>();

        foreach (var row in table.Rows)
        {
            var match = Regex.Match(
                row.Cells[0].Trim(),
                @"^(?<site>[0-9]+)-[0-9]+$",
                RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));

            if (!match.Success)
            {
                throw new InvalidDataException(
                    $"Excel row {row.ExcelRow}: invalid MUX name.");
            }

            siteCodes.Add(
                MuxInstallationReferenceParser.SiteKey(
                    match.Groups["site"].Value));
        }

        if (siteCodes.Distinct().Count() != 1)
        {
            throw new InvalidDataException(
                "Import one site's MUX installations per file.");
        }

        string siteCode = siteCodes[0];

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                ct);

        // Resolve leading-zero differences without changing stored IDs.
        var siteIds = await _context.Sites
            .Select(site => site.Id)
            .ToListAsync(ct);

        var matchingSites = siteIds.Where(id =>
                MuxInstallationReferenceParser.SiteKey(id) == siteCode)
            .ToList();

        if (matchingSites.Count != 1)
        {
            throw new InvalidDataException(
                matchingSites.Count == 0
                    ? "The MUX site does not exist. Create the site first."
                    : "Multiple site IDs match the MUX site.");
        }

        string siteId = matchingSites[0];

        var type = await _context.MuxTypes
            .Include(item => item.DefaultCards)
            .SingleOrDefaultAsync(item => item.Id == muxTypeId, ct)
            ?? throw new InvalidDataException("Select a valid MUX type.");

        if (!MuxStructureRules.UsesShelves(type.Model))
        {
            throw new InvalidDataException(
                "This file requires a model using shelf.card.port positions.");
        }

        var errors = MuxStructureRules.Validate(
            type.Model,
            type.DefaultCards.ToList());

        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                "Correct the selected MUX type: " +
                string.Join(" ", errors));
        }

        var muxes = await _context.Muxes
            .Where(mux => mux.SiteId == siteId)
            .Include(mux => mux.Cards)
                .ThenInclude(card => card.Ports)
            .ToListAsync(ct);


        var existingAssignments = await _context.MuxPorts
            .AsNoTracking()
            .Where(port => port.StmId != null)
            .Select(port => new
            {
                StmId = port.StmId!.Value,
                PortId = port.Id
            })
            .ToListAsync(ct);

        var assignments = existingAssignments.ToDictionary(
            item => item.StmId,
            item => item.PortId);

        var firstStmRows = new Dictionary<Guid, int>();

        var firstPositionRows = new Dictionary<
            (string Mux, int Shelf, int Card, int Port),
            int>();

        foreach (var row in table.Rows)
        {
            var reference = MuxInstallationReferenceParser.Parse(
                row,
                out string error);

            if (reference == null)
            {
                row.Result = error;
                continue;
            }

            var inventoryResult = await EnsureStmAsync(
                siteId,
                reference,
                ct);

            if (inventoryResult.Stm == null)
            {
                row.Result = inventoryResult.Error;
                continue;
            }

            var stm = inventoryResult.Stm;

            // Keep the first resolved occurrence in Excel order.
            if (firstStmRows.TryGetValue(stm.Id, out int firstStmRow))
            {
                row.Result =
                    $"Duplicate STM. First occurrence: Excel row {firstStmRow}.";

                continue;
            }

            firstStmRows.Add(stm.Id, row.ExcelRow);

            var positionKey = (
                reference.MuxName.ToUpperInvariant(),
                reference.Shelf,
                reference.Card,
                reference.Port);

            if (firstPositionRows.TryGetValue(
                    positionKey,
                    out int firstPositionRow))
            {
                row.Result =
                    $"Duplicate position. First occurrence: " +
                    $"Excel row {firstPositionRow}.";

                continue;
            }

            firstPositionRows.Add(positionKey, row.ExcelRow);

            var namedMuxes = muxes.Where(mux =>
                    mux.Name.Equals(
                        reference.MuxName,
                        StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (namedMuxes.Count > 1)
            {
                row.Result = "Multiple MUXes match this name.";
                continue;
            }

            var existingMux = namedMuxes.SingleOrDefault();

            if (existingMux != null &&
                existingMux.Model != type.Model)
            {
                row.Result =
                    "Existing MUX model differs from the selected type.";

                continue;
            }

            // A new candidate remains detached until the row passes validation.
            var targetMux = existingMux ??
                CreateMux(siteId, reference.MuxName, type);

            var card = targetMux.Cards.SingleOrDefault(item =>
                item.Section == MuxSection.Standard &&
                item.ShelfNumber == reference.Shelf &&
                item.SlotNumber == reference.Card);

            // Do not replace an existing LTU card with an STM card.
            if (card != null && card.Category != CardCategory.STM)
            {
                row.Result =
                    "This card position is occupied by a non-STM card.";

                continue;
            }

            if (card == null)
            {
                card = new MuxCard
                {
                    Id = Guid.NewGuid(),
                    MuxId = targetMux.Id,
                    Mux = targetMux,
                    Category = CardCategory.STM,
                    Section = MuxSection.Standard,
                    ShelfNumber = reference.Shelf,
                    SlotNumber = reference.Card,
                    IsRequired = false
                };

                targetMux.Cards.Add(card);

                // Existing MUXes are already tracked.
                // New MUXes are added with their entire graph later.
                if (existingMux != null)
                {
                    _context.MuxCards.Add(card);
                }
            }

            var port = card.Ports.SingleOrDefault(item =>
                item.PortNumber == reference.Port);

            if (port == null)
            {
                port = new MuxPort
                {
                    Id = Guid.NewGuid(),
                    MuxCardId = card.Id,
                    MuxCard = card,
                    PortNumber = reference.Port,
                    Status = MuxPortStatus.Available
                };

                card.Ports.Add(port);

                if (existingMux != null)
                {
                    _context.MuxPorts.Add(port);
                }
            }

            if (port.E1Id.HasValue ||
                (port.StmId.HasValue && port.StmId != stm.Id))
            {
                row.Result = "Port is assigned to another resource.";
                continue;
            }

            if (port.Status is
                MuxPortStatus.Wrong or MuxPortStatus.Damaged)
            {
                row.Result = "Port is marked Wrong or Damaged.";
                continue;
            }

            if (assignments.TryGetValue(
                    stm.Id,
                    out Guid assignedPortId) &&
                assignedPortId != port.Id)
            {
                row.Result = "STM is already installed on another port.";
                continue;
            }

            if (port.StmId == stm.Id)
            {
                row.Installed = true;
                row.Result = "Already installed at this position.";
                continue;
            }

            if (port.Status != MuxPortStatus.Available)
            {
                row.Result = "Port is not available.";
                continue;
            }

            if (existingMux == null)
            {
                _context.Muxes.Add(targetMux);
                muxes.Add(targetMux);
            }

            port.StmId = stm.Id;
            port.Status = MuxPortStatus.Connected;

            assignments[stm.Id] = port.Id;

            row.Installed = true;
            row.Result = "Installed.";
        }

        string fileName = Path.GetFileName(
            file.FileName ?? "MUX-installations.xlsx");

        if (fileName.Length > 255)
            fileName = fileName[..255];

        _context.MuxInstallationImports.Add(
            new MuxInstallationImport
            {
                SiteId = siteId,
                FileName = fileName,
                TableJson = JsonSerializer.Serialize(table)
            });

        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return table;
    }

    private static Mux CreateMux(
        string siteId,
        string name,
        MuxType type)
    {
        var mux = new Mux
        {
            Id = Guid.NewGuid(),
            SiteId = siteId,
            Name = name,
            MuxTypeId = type.Id,
            Model = type.Model
        };

        foreach (var definition in type.DefaultCards)
        {
            var card = new MuxCard
            {
                Id = Guid.NewGuid(),
                MuxId = mux.Id,
                Category = definition.Category,
                Section = definition.Section,
                ShelfNumber = definition.ShelfNumber,
                SlotNumber = definition.SlotNumber,
                IsRequired = definition.IsRequired
            };

            for (int number = 1; number <= definition.PortCount; number++)
            {
                card.Ports.Add(new MuxPort
                {
                    Id = Guid.NewGuid(),
                    MuxCardId = card.Id,
                    PortNumber = number,
                    Status = MuxPortStatus.Available
                });
            }

            mux.Cards.Add(card);
        }

        return mux;
    }
}