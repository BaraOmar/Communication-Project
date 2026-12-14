using CommunicationProject.Models;
using CommunicationProject.Services.Muxes;
using CommunicationProject.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static CommunicationProject.Models.E1;

namespace CommunicationProject.Controllers;

public partial class PathEndpointsController
{
    private sealed record ResourceChoice(
        string Value,
        string Text,
        Guid LinkId,
        Guid? StmId);

    private sealed record ChannelChoice(Guid Value, string Text);

    [HttpGet]
    public async Task<IActionResult> GetOptions(
        PathEndpointOperation operation = PathEndpointOperation.StartNew,
        Guid? customerConnectionId = null,
        string? siteId = null,
        Guid? muxId = null,
        string? resourceKey = null,
        Guid? e1Id = null,
        CancellationToken ct = default)
    {
        if (!Enum.IsDefined(operation) || !ModelState.IsValid)
            return BadRequest(new { message = "Invalid selection." });

        try
        {
            var model = new PathEndpointPageViewModel
            {
                Operation = operation,
                CustomerConnectionId = customerConnectionId,
                SiteId = siteId?.Trim(),
                MuxId = muxId
            };

            var target = await PopulateAsync(model, ct);

            if (!ModelState.IsValid)
            {
                return BadRequest(new
                {
                    message = string.Join(" ",
                        ModelState.Values.SelectMany(value => value.Errors)
                            .Select(error => error.ErrorMessage))
                });
            }

            bool startNew = operation == PathEndpointOperation.StartNew;

            if (target?.E1.StmId is Guid endpointStmId)
            {
                var installedPort = await _context.MuxPorts
                    .AsNoTracking()
                    .Include(port => port.Stm)
                    .Include(port => port.MuxCard)
                        .ThenInclude(card => card.Mux)
                    .SingleOrDefaultAsync(port =>
                        port.StmId == endpointStmId &&
                        port.MuxCard.Category == CardCategory.STM, ct);

                if (installedPort == null)
                {
                    string stmNumber = await _context.Stms
                        .AsNoTracking()
                        .Where(stm => stm.Id == endpointStmId)
                        .Select(stm => stm.Number)
                        .SingleOrDefaultAsync(ct)
                        ?? "?";

                    model.MuxOptions.Clear();

                    model.EndpointDescription =
                        $"Site {target.SiteId} — " +
                        $"{target.E1.Link.DisplayName} — " +
                        $"OP {stmNumber} E1 ({target.E1.E1Number}) — " +
                        "This OP is not installed on a MUX.";
                }
                else
                {
                    var card = installedPort.MuxCard;

                    // Only the MUX containing this exact endpoint STM.
                    if (card.Mux.SiteId != target.SiteId)
                    {
                        throw new InvalidDataException(
                            $"The endpoint is at site {target.SiteId}, but its OP " +
                            $"is installed on a MUX at site {card.Mux.SiteId}.");
                    }

                    if (!EligibleModels.Contains(card.Mux.Model))
                    {
                        throw new InvalidDataException(
                            $"MUX model '{card.Mux.Model}' is excluded from LTU termination.");
                    }

                    if (!await _context.MuxCards.AnyAsync(item =>
                            item.MuxId == card.MuxId &&
                            item.Category == CardCategory.LTU, ct))
                    {
                        throw new InvalidDataException(
                            "The MUX containing this OP has no LTU card.");
                    }

                    model.MuxOptions = model.MuxOptions
                        .Where(option =>
                            Guid.TryParse(option.Value, out Guid optionId) &&
                            optionId == card.MuxId)
                        .ToList();

                    string stmDisplay = MuxDisplay.StmLabel(
                        card.Mux.Model,
                        card.ShelfNumber,
                        card.SlotNumber,
                        installedPort.PortNumber,
                        installedPort.Stm!.Number);

                    string e1Display = MuxDisplay.E1Label(
                        card.Mux.Model,
                        target.E1.E1Number);

                    model.EndpointDescription =
                        $"Site {target.SiteId} — " +
                        $"{target.E1.Link.DisplayName} — " +
                        $"{stmDisplay} {e1Display}";
                }
            }

            var requestedMuxOption = model.MuxOptions
                .FirstOrDefault(option =>
                    muxId.HasValue &&
                    Guid.TryParse(option.Value, out Guid optionId) &&
                    optionId == muxId.Value);

            string selectedMux = requestedMuxOption?.Value
                ?? (model.MuxOptions.Count == 1
                    ? model.MuxOptions[0].Value!
                    : "");

            Mux? mux = Guid.TryParse(selectedMux, out Guid selectedMuxId)
                ? await _context.Muxes.AsNoTracking()
                    .FirstOrDefaultAsync(item => item.Id == selectedMuxId, ct)
                : null;

            var resources = new List<ResourceChoice>();
            var channels = new List<ChannelChoice>();
            ResourceChoice? resource = null;
            E1? endpoint = target?.E1;

            if (startNew && mux != null)
            {
                resources = await GetResourcesAsync(mux, ct);

                resource = resources.FirstOrDefault(item =>
                    string.Equals(
                        item.Value, resourceKey,
                        StringComparison.OrdinalIgnoreCase));

                if (resource == null && resources.Count == 1)
                    resource = resources[0];

                if (resource != null)
                {
                    channels = await GetNewChannelsAsync(resource, ct);

                    if (e1Id.HasValue &&
                        channels.Any(item => item.Value == e1Id.Value))
                    {
                        endpoint = await _context.E1s
                            .AsNoTracking()
                            .Include(item => item.Link)
                            .FirstOrDefaultAsync(item => item.Id == e1Id.Value, ct);
                    }
                }
            }

            var physicalNumbers = mux?.Model == MuxModel.Tellab
                ? new[]
                    {
                        mux.FirstPhysicalStmNumber,
                        mux.SecondPhysicalStmNumber
                    }
                    .Where(number =>
                        number.HasValue &&
                        number.Value >= 29 &&
                        number.Value <= 31)
                    .Select(number => number!.Value)
                    .Distinct()
                    .OrderBy(number => number)
                    .ToArray()
                : Array.Empty<int>();

            if (mux?.Model == MuxModel.Tellab &&
                physicalNumbers.Length != 2)
            {
                throw new InvalidDataException(
                    "Configure this Tellab's two physical OP numbers.");
            }

            Guid? assignedPortId = null;
            int? assignedPhysicalNumber = null;
            var ports = new List<MuxPort>();

            if (mux != null && endpoint != null)
            {
                var assigned = await _context.MuxPorts
                    .AsNoTracking()
                    .Where(port => port.E1Id == endpoint.Id)
                    .Select(port => new
                    {
                        port.Id,
                        port.PhysicalStmNumber,
                        MuxId = port.MuxCard.MuxId
                    })
                    .SingleOrDefaultAsync(ct);

                if (assigned != null && assigned.MuxId != mux.Id)
                {
                    throw new InvalidDataException(
                        "This E1 already uses an LTU on another MUX.");
                }

                assignedPortId = assigned?.Id;
                assignedPhysicalNumber = assigned?.PhysicalStmNumber;

                ports = await _context.MuxPorts
                    .AsNoTracking()
                    .Include(port => port.MuxCard)
                    .Where(port =>
                        port.MuxCard.MuxId == mux.Id &&
                        port.MuxCard.Category == CardCategory.LTU &&
                        port.StmId == null &&
                        !_context.PathEndpoints.Any(registered =>
                            registered.MuxPortId == port.Id) &&
                        (
                            assignedPortId.HasValue
                                ? port.Id == assignedPortId.Value &&
                                  (
                                      port.Status == MuxPortStatus.Available ||
                                      port.Status == MuxPortStatus.Connected
                                  )
                                : port.E1Id == null &&
                                  port.Status == MuxPortStatus.Available
                        ))
                    .OrderBy(port => port.MuxCard.ShelfNumber)
                    .ThenBy(port => port.MuxCard.SlotNumber)
                    .ThenBy(port => port.PortNumber)
                    .ToListAsync(ct);
            }

            return Json(new
            {
                connections = model.ConnectionOptions.Select(option => new
                {
                    value = option.Value,
                    text = option.Text
                }),
                siteId = model.SiteId,
                endpointDescription = model.EndpointDescription,
                muxes = model.MuxOptions.Select(option => new
                {
                    value = option.Value,
                    text = option.Text
                }),
                muxId = selectedMux,
                resources = resources.Select(item => new
                {
                    value = item.Value,
                    text = item.Text
                }),
                resourceKey = resource?.Value,
                e1s = channels.Select(item => new
                {
                    value = item.Value,
                    text = item.Text
                }),
                e1Id = endpoint?.Id,
                isTellab = mux?.Model == MuxModel.Tellab,
                physicalStmNumbers = physicalNumbers,
                assignedPhysicalStmNumber = assignedPhysicalNumber,
                assignedLtuPortId = assignedPortId,
                ltuPorts = ports.Select(port => new
                {
                    value = port.Id,
                    text = MuxDisplay.LtuLabel(
                        mux!.Model,
                        port.MuxCard.ShelfNumber,
                        port.MuxCard.SlotNumber,
                        port.PortNumber)
                })
            });
        }
        catch (InvalidDataException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
    }

    private async Task<List<ResourceChoice>> GetResourcesAsync(
        Mux mux,
        CancellationToken ct)
    {
        var stmPorts = await _context.MuxPorts
            .AsNoTracking()
            .Where(port =>
                port.MuxCard.MuxId == mux.Id &&
                port.MuxCard.Category == CardCategory.STM &&
                port.StmId != null &&
                port.Stm!.Link.SiteFromId == mux.SiteId &&
                port.Stm.Link.LinkType.Name == "SDH")
            .Select(port => new
            {
                StmId = port.StmId!.Value,
                port.Stm!.LinkId,
                LinkName = CommunicationLink.FormatDisplayName(
                    port.Stm.Link.Name, port.Stm.Link.SiteFromId, port.Stm.Link.SiteToId),
                RemoteSite = port.Stm.Link.SiteToId,
                StmNumber = port.Stm.Number,
                Shelf = port.MuxCard.ShelfNumber,
                Card = port.MuxCard.SlotNumber,
                Port = port.PortNumber
            })
            .ToListAsync(ct);

        var result = stmPorts.Select(port => new ResourceChoice(
            $"STM:{port.StmId}",
            MuxDisplay.StmLabel(
                mux.Model, port.Shelf, port.Card, port.Port, port.StmNumber)
                + $" [{port.RemoteSite} · {port.LinkName}]",
            port.LinkId,
            port.StmId)).ToList();

        var pdhLinks = await _context.CommunicationLinks
            .AsNoTracking()
            .Where(link =>
                link.SiteFromId == mux.SiteId &&
                link.LinkType.Name == "PDH")
            .OrderBy(link => link.SiteToId)
            .ThenBy(link => link.Name)
            .Select(link => new { link.Id, link.Name, link.SiteToId })
            .ToListAsync(ct);

        result.AddRange(pdhLinks.Select(link => new ResourceChoice(
            $"PDH:{link.Id}",
            $"{link.Name} [{link.SiteToId}]",
            link.Id,
            null)));

        return result;
    }

    private async Task<List<ChannelChoice>> GetNewChannelsAsync(
        ResourceChoice resource,
        CancellationToken ct)
    {
        var rows = await _context.E1s
            .AsNoTracking()
            .Where(e1 =>
                e1.EthernetPortId == null && e1.EthernetLaneId == null &&
                e1.ConnectedE1!.EthernetPortId == null && e1.ConnectedE1.EthernetLaneId == null &&
                e1.LinkId == resource.LinkId &&
                e1.StmId == resource.StmId &&
                e1.Status == E1OperationalStatus.Available &&
                e1.CrossConnectionState == E1CrossConnectionState.Available &&
                e1.ConnectionGroupId == null &&
                e1.JoinE1Id == null &&
                e1.ConnectionType != E1ConnectionType.Logical &&
                e1.ConnectedE1 != null &&
                e1.ConnectedE1.ConnectedE1Id == e1.Id &&
                e1.ConnectedE1.Status == E1OperationalStatus.Available &&
                e1.ConnectedE1.CrossConnectionState ==
                    E1CrossConnectionState.Available &&
                e1.ConnectedE1.ConnectionGroupId == null &&
                e1.ConnectedE1.JoinE1Id == null &&
                e1.ConnectedE1.ConnectionType != E1ConnectionType.Logical &&
                !_context.CustomerConnectionSegments.Any(segment =>
                    segment.E1Id == e1.Id ||
                    segment.E1Id == e1.ConnectedE1Id) &&
                !_context.PathEndpoints.Any(endpoint =>
                    endpoint.E1Id == e1.Id ||
                    endpoint.E1Id == e1.ConnectedE1Id) &&
                !_context.MuxPorts.Any(port =>
                    port.E1Id == e1.ConnectedE1Id))
            .OrderBy(e1 => e1.E1Number)
            .Select(e1 => new { e1.Id, e1.E1Number })
            .ToListAsync(ct);

        return rows.Select(row => new ChannelChoice(
            row.Id,
            resource.StmId.HasValue
                ? row.E1Number
                : $"Port {row.E1Number}"))
            .ToList();
    }
}