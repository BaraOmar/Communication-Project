using CommunicationProject.Data;
using CommunicationProject.Models;
using CommunicationProject.Services.Muxes;
using CommunicationProject.ViewModels;
using Microsoft.EntityFrameworkCore;
using System.Data;
using static CommunicationProject.Models.E1;

namespace CommunicationProject.Services.CommunicationPaths;

public sealed record PathEndpointTarget(
    CustomerConnection Connection,
    E1 E1,
    string SiteId,
    PathEndpointRole Role);

public sealed class PathEndpointService
{
    private readonly CommunicationDbContext _context;

    public PathEndpointService(CommunicationDbContext context)
    {
        _context = context;
    }

    public static bool SupportsTermination(MuxModel model) =>
        MuxStructureRules.IsSupported(model) &&
        model != MuxModel.Xmp;

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }

    private static E1 ValidatePair(E1 local, string siteId)
    {
        var remote = local.ConnectedE1
            ?? throw new InvalidDataException(
                "The opposite E1 endpoint is missing.");

        Require(
            local.Link.SiteFromId == siteId &&
            remote.ConnectedE1Id == local.Id &&
            local.ConnectedE1Id == remote.Id &&
            local.Link.ConnectedLinkId == remote.LinkId &&
            remote.Link.ConnectedLinkId == local.LinkId &&
            remote.Link.SiteFromId == local.Link.SiteToId &&
            remote.Link.SiteToId == siteId &&
            local.StmId.HasValue == remote.StmId.HasValue,
            "The selected E1 has an invalid opposite endpoint.");

        Require(
            local.ConnectionType != E1ConnectionType.Logical &&
            remote.ConnectionType != E1ConnectionType.Logical,
            "Logical link inventory cannot be physically terminated.");

        return remote;
    }

    public async Task<PathEndpointTarget> GetTargetAsync(
        Guid connectionId,
        PathEndpointRole role,
        CancellationToken ct = default)
    {
        Require(
            Enum.IsDefined(role),
            "Select a valid endpoint operation.");

        var connection = await _context.CustomerConnections
            .Include(item => item.Customer)
            .Include(item => item.CommunicationPath)
            .Include(item => item.Segments)
                .ThenInclude(segment => segment.CommunicationPathSegment)
            .Include(item => item.Segments)
                .ThenInclude(segment => segment.E1)
                    .ThenInclude(e1 => e1.Link)
            .Include(item => item.Segments)
                .ThenInclude(segment => segment.E1)
                    .ThenInclude(e1 => e1.ConnectedE1)
                        .ThenInclude(e1 => e1!.Link)
            .FirstOrDefaultAsync(item => item.Id == connectionId, ct)
            ?? throw new InvalidDataException(
                "The selected customer path was not found.");

        Require(
            connection.IsActive &&
            connection.Customer.IsActive &&
            connection.CommunicationPath.IsActive,
            "The selected customer path is inactive.");

        var segments = connection.Segments
            .OrderBy(segment => segment.CommunicationPathSegment.Order)
            .ToList();

        Require(segments.Count > 0, "The path has no assigned segments.");

        E1? previousRemote = null;
        int? previousOrder = null;

        foreach (var segment in segments)
        {
            var local = segment.E1;
            var remote = ValidatePair(local, local.Link.SiteFromId);

            Require(
                local.LinkId ==
                    segment.CommunicationPathSegment.CommunicationLinkId &&
                local.ConnectionGroupId == connection.ConnectionGroupId &&
                remote.ConnectionGroupId == connection.ConnectionGroupId,
                "The path contains inconsistent E1 assignments.");

            if (previousRemote != null)
            {
                Require(
                    segment.CommunicationPathSegment.Order ==
                        previousOrder!.Value + 1 &&
                    previousRemote.Link.SiteFromId == local.Link.SiteFromId &&
                    previousRemote.JoinE1Id == local.Id &&
                    local.JoinE1Id == previousRemote.Id,
                    "The path contains disconnected sections. " +
                    "Repair or split it before assigning an endpoint.");
            }

            previousRemote = remote;
            previousOrder = segment.CommunicationPathSegment.Order;
        }

        var endpoint = role == PathEndpointRole.Source
            ? segments[0].E1
            : segments[^1].E1.ConnectedE1!;

        Require(
            endpoint.JoinE1Id == null &&
            endpoint.Status == E1OperationalStatus.Connected &&
            endpoint.CrossConnectionState ==
                E1CrossConnectionState.ExtendExistingPath,
            "The selected end is not an available open path endpoint.");

        Require(
            !await _context.PathEndpoints.AnyAsync(item =>
                item.CustomerConnectionId == connection.Id &&
                item.Role == role, ct),
            "This endpoint already has a registered physical termination.");

        return new PathEndpointTarget(
            connection,
            endpoint,
            endpoint.Link.SiteFromId,
            role);
    }

    public async Task<PathEndpointTarget> SaveAsync(
        PathEndpointPageViewModel model,
        CancellationToken ct = default)
    {
        var operation = model.Operation
            ?? throw new InvalidDataException("Select an operation.");

        Require(Enum.IsDefined(operation), "Select a valid operation.");

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, ct);

        var role = operation == PathEndpointOperation.EndExisting
            ? PathEndpointRole.Destination
            : PathEndpointRole.Source;

        CustomerConnection? connection = null;
        E1 endpoint;
        E1? opposite = null;

        if (operation == PathEndpointOperation.StartNew)
        {
            string siteId = model.SiteId?.Trim() ?? string.Empty;

            endpoint = await _context.E1s
                .Include(e1 => e1.Link)
                .Include(e1 => e1.ConnectedE1)
                    .ThenInclude(e1 => e1!.Link)
                .FirstOrDefaultAsync(
                    e1 => e1.Id == model.E1Id.GetValueOrDefault(), ct)
                ?? throw new InvalidDataException(
                    "Select a valid outgoing E1 or PDH port.");

            opposite = ValidatePair(endpoint, siteId);

            string[] resource = (model.ResourceKey ?? "")
                .Trim()
                .Split(':', 2, StringSplitOptions.TrimEntries);

            bool validResource =
                resource.Length == 2 &&
                Guid.TryParse(resource[1], out Guid resourceId) &&
                (
                    resource[0].Equals(
                        "STM", StringComparison.OrdinalIgnoreCase)
                        ? endpoint.StmId == resourceId
                        : resource[0].Equals(
                            "PDH", StringComparison.OrdinalIgnoreCase) &&
                          endpoint.StmId == null &&
                          endpoint.LinkId == resourceId
                );

            Require(
                validResource,
                "The outgoing E1 does not match the selected resource.");

            foreach (var e1 in new[] { endpoint, opposite })
            {
                Require(
                    e1.EthernetPortId == null && e1.EthernetLaneId == null &&
                    e1.Status == E1OperationalStatus.Available &&
                    e1.CrossConnectionState ==
                        E1CrossConnectionState.Available &&
                    e1.ConnectionGroupId == null &&
                    e1.JoinE1Id == null,
                    "Both endpoints of the selected E1 pair must be unused.");
            }

            Require(
                !await _context.CustomerConnectionSegments.AnyAsync(
                    segment =>
                        segment.E1Id == endpoint.Id ||
                        segment.E1Id == opposite.Id, ct),
                "The selected E1 pair already belongs to a customer.");

            Require(
                !await _context.PathEndpoints.AnyAsync(
                    item =>
                        item.E1Id == endpoint.Id ||
                        item.E1Id == opposite.Id, ct),
                "The selected E1 pair already has an endpoint termination.");

            Require(
                !await _context.MuxPorts.AnyAsync(
                    port => port.E1Id == opposite.Id, ct),
                "The opposite endpoint already has a physical assignment.");
        }
        else
        {
            var target = await GetTargetAsync(
                model.CustomerConnectionId.GetValueOrDefault(),
                role,
                ct);

            connection = target.Connection;
            endpoint = target.E1;

            // Existing endpoint identity comes from the database.
            model.SiteId = target.SiteId;
        }

        var mux = await _context.Muxes
            .FirstOrDefaultAsync(
                item => item.Id == model.MuxId.GetValueOrDefault(), ct)
            ?? throw new InvalidDataException("Select an installed MUX.");

        Require(
            SupportsTermination(mux.Model),
            "This MUX model is excluded from LTU endpoint termination.");

        Require(
            mux.SiteId == endpoint.Link.SiteFromId,
            "The MUX must belong to the endpoint site.");

        if (endpoint.StmId.HasValue)
        {
            Require(
                await _context.MuxPorts.AnyAsync(port =>
                    port.StmId == endpoint.StmId &&
                    port.MuxCard.Category == CardCategory.STM &&
                    port.MuxCard.MuxId == mux.Id &&
                    port.Stm!.LinkId == endpoint.LinkId, ct),
                "The selected SDH OP must be installed on this MUX.");
        }

        var ltu = await _context.MuxPorts
            .Include(port => port.MuxCard)
            .FirstOrDefaultAsync(
                port => port.Id == model.LtuPortId.GetValueOrDefault(), ct)
            ?? throw new InvalidDataException("Select an LTU port.");

        Require(
            ltu.MuxCard.MuxId == mux.Id &&
            ltu.MuxCard.Category == CardCategory.LTU &&
            !ltu.StmId.HasValue,
            "Select an LTU port on the selected MUX.");

        bool alreadyAssignedToEndpoint = ltu.E1Id == endpoint.Id;

        Require(
            (!ltu.E1Id.HasValue || alreadyAssignedToEndpoint) &&
            (
                ltu.Status == MuxPortStatus.Available ||
                (
                    alreadyAssignedToEndpoint &&
                    ltu.Status == MuxPortStatus.Connected
                )
            ),
            "The selected LTU port is unavailable.");

        Require(
            !await _context.MuxPorts.AnyAsync(port =>
                port.E1Id == endpoint.Id && port.Id != ltu.Id, ct),
            "This endpoint already uses another LTU port.");

        Require(
            !await _context.PathEndpoints.AnyAsync(item =>
                item.E1Id == endpoint.Id ||
                item.MuxPortId == ltu.Id, ct),
            "This E1 or LTU port already has an endpoint termination.");

        int? physicalStmNumber = null;

        if (mux.Model == MuxModel.Tellab)
        {
            var configured = new[]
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
                .ToList();

            Require(
                configured.Count == 2 &&
                model.PhysicalStmNumber.HasValue &&
                configured.Contains(model.PhysicalStmNumber.Value),
                "Select a configured Tellab physical VC4.");

            Require(
                !alreadyAssignedToEndpoint ||
                !ltu.PhysicalStmNumber.HasValue ||
                ltu.PhysicalStmNumber == model.PhysicalStmNumber,
                "Keep the existing LTU assignment's physical VC4.");

            physicalStmNumber = model.PhysicalStmNumber;
        }

        if (connection == null)
        {
            connection = await CreateConnectionAsync(
                endpoint,
                opposite!,
                model.CustomerName,
                ct);
        }

        endpoint.ConnectionType = E1ConnectionType.Physical;

        ltu.E1Id = endpoint.Id;
        ltu.PhysicalStmNumber = physicalStmNumber;
        ltu.Status = MuxPortStatus.Connected;

        _context.PathEndpoints.Add(new PathEndpoint
        {
            CustomerConnectionId = connection.Id,
            CustomerConnection = connection,
            Role = role,
            E1Id = endpoint.Id,
            E1 = endpoint,
            MuxPortId = ltu.Id,
            MuxPort = ltu
        });

        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new PathEndpointTarget(
            connection,
            endpoint,
            endpoint.Link.SiteFromId,
            role);
    }

    private async Task<CustomerConnection> CreateConnectionAsync(
        E1 local,
        E1 remote,
        string? suppliedName,
        CancellationToken ct)
    {
        string name = suppliedName?.Trim() ?? string.Empty;

        Require(
            name.Length is >= 1 and <= 200,
            "Enter a customer name of 1–200 characters.");

        var customer = await _context.Customers
            .FirstOrDefaultAsync(item => item.Name == name, ct);

        if (customer == null)
        {
            customer = new Customer { Name = name };
            _context.Customers.Add(customer);
        }
        else
        {
            Require(customer.IsActive, "The selected customer is inactive.");
        }

        // Reuse an existing route containing this single directional link.
        var path = await _context.CommunicationPaths
            .Include(item => item.Segments)
            .Where(item =>
                item.IsActive &&
                item.Segments.Count == 1 &&
                item.Segments.Any(segment =>
                    segment.Order == 1 &&
                    segment.CommunicationLinkId == local.LinkId))
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.Id)
            .FirstOrDefaultAsync(ct);

        if (path == null)
        {
            path = new CommunicationPath();

            string label =
                $"{local.Link.SiteFromId} → {local.Link.SiteToId}";

            string suffix = $" [{path.Id:N}]";

            path.Name =
                label[..Math.Min(label.Length, 200 - suffix.Length)]
                + suffix;

            path.Segments.Add(new CommunicationPathSegment
            {
                CommunicationPathId = path.Id,
                CommunicationLinkId = local.LinkId,
                Order = 1
            });

            _context.CommunicationPaths.Add(path);
        }

        var connection = new CustomerConnection
        {
            CustomerId = customer.Id,
            Customer = customer,
            CommunicationPathId = path.Id,
            CommunicationPath = path
        };

        connection.Segments.Add(new CustomerConnectionSegment
        {
            CustomerConnectionId = connection.Id,
            CommunicationPathSegmentId = path.Segments.Single().Id,
            E1Id = local.Id
        });

        _context.CustomerConnections.Add(connection);

        foreach (var e1 in new[] { local, remote })
        {
            e1.ConnectionGroupId = connection.ConnectionGroupId;
            e1.ConnectionType = E1ConnectionType.Physical;
            e1.Status = E1OperationalStatus.Connected;

            // Registered physical endpoints will be excluded by the
            // Cross Connection guards added in the integration batch.
            e1.CrossConnectionState =
                E1CrossConnectionState.ExtendExistingPath;
        }

        return connection;
    }
}