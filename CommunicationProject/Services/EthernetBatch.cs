using CommunicationProject.Data;
using CommunicationProject.Models;
using CommunicationProject.Services.Muxes;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using static CommunicationProject.Models.E1;

namespace CommunicationProject.Services;

public sealed class EthernetError(string message) : Exception(message);

public sealed class EthernetCommand
{
    public Guid? Port { get; set; }
    public Guid? Group { get; set; }
    public string Token { get; set; } = "";
    public string Operation { get; set; } = "";
    public int Number { get; set; }
    public Guid? Selected { get; set; }
    public Guid[] Assign { get; set; } = [];
    public List<EthernetPair> Pairs { get; set; } = [];
}

public sealed record EthernetPair(Guid Incoming, Guid Target, Guid? Ltu, int? Physical);

// Load a fresh copy for each POST inside the serializable site transaction.
public sealed class EthernetBatch(CommunicationDbContext db)
{
    public MuxPort? Port { get; private set; }
    public List<EthernetLane> Lines { get; private set; } = [];
    public List<E1> Assigned { get; private set; } = [];
    public List<E1> Options { get; private set; } = [];
    public List<MuxPort> Ltus { get; private set; } = [];
    public Dictionary<Guid, E1> Channels { get; private set; } = [];
    private Dictionary<Guid, MuxPort> carriers = [];
    private HashSet<Guid> blocked = [];
    public string? Site { get; private set; }
    public string Token { get; private set; } = "";
    public bool Open => Lines.Count > 0 && Lines.All(l => !l.Released && l.DestinationId == null && Intact(l));

    // Verify alternate link crossings and local joins against the live inventory.
    // A final repeated ID represents explicit termination on the arrival itself.
    public bool Intact(EthernetLane line)
    {
        if (line.Released) return false;
        var hops = line.Hops;
        E1? previous = null;
        for (int i = 0; i < hops.Count; i++)
        {
            if (!Channels.TryGetValue(hops[i].E1Id, out var current) ||
                current.EthernetLaneId != line.Id || current.Link.SiteFromId != hops[i].Site ||
                current.Status != E1OperationalStatus.Connected || current.ConnectionGroupId != null)
                return false;
            if (previous == null)
            {
                if (current.EthernetPortId != line.SourceId) return false;
            }
            else if (i % 2 == 1)
            {
                if (previous.ConnectedE1Id != current.Id || current.ConnectedE1Id != previous.Id) return false;
            }
            else if (previous == current)
            {
                if (line.DestinationId == null || i != hops.Count - 1 || current.JoinE1Id != null) return false;
            }
            else if (previous.JoinE1Id != current.Id || current.JoinE1Id != previous.Id) return false;
            previous = current;
        }
        return previous != null && (line.DestinationId == null
            ? previous.Id == line.HeadId && previous.JoinE1Id == null
            : previous.EthernetPortId == line.DestinationId);
    }
    public int Required => (Port?.EthernetNumber ?? 0) / 2;
    public int Free => Assigned.Count(IsAvailable);
    public bool IsAvailable(E1 e) => Usable(e) && Carrier(e) is { } c && c.MuxCard.MuxId == Port?.MuxCard.MuxId;
    public static string Name(MuxPort p) =>
        $"{p.MuxCard.Mux.SiteId} / {p.MuxCard.Mux.Name} / {MuxDisplay.CardPosition(p.MuxCard)} / {p.MuxCard.EthernetPrefix} {p.PortNumber}";

    public static string State(IEnumerable<EthernetLane> group) =>
        group.All(l => l.Released) ? "Fully released" : group.Any(l => l.Released) ? "Partially released" :
        group.All(l => l.DestinationId != null) ? "Fully connected" : "Incomplete";

    public MuxPort? Carrier(E1 e) => carriers.GetValueOrDefault(e.StmId ?? Guid.Empty);
    public string Label(E1 e)
    {
        var p = Carrier(e);
        var c = p?.MuxCard;
        var position = c == null ? (e.Stm == null ? "PDH" : $"OP {e.Stm.Number}") :
            $"{c.Mux.Name} / {MuxDisplay.StmLabel(c.Mux.Model, c.ShelfNumber, c.SlotNumber, p!.PortNumber, e.Stm?.Number)}";
        return $"{e.Link.SiteFromId} → {e.Link.SiteToId} · {e.Link.DisplayName} · {position} · " +
            MuxDisplay.E1Label(c?.Mux.Model ?? MuxModel.Undefined, e.E1Number);
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new EthernetError(message);
    }

    public async Task Load(Guid? port, Guid? group)
    {
        var ports = db.MuxPorts.Include(p => p.MuxCard).ThenInclude(c => c.Mux);
        if (port != null)
        {
            Port = await ports.SingleOrDefaultAsync(p => p.Id == port && p.MuxCard.Category == CardCategory.Ethernet)
                ?? throw new EthernetError("Ethernet port no longer exists.");
            Site = Port.MuxCard.Mux.SiteId;
        }
        if (group != null)
        {
            Lines = await db.EthernetLanes.Where(l => l.GroupId == group).OrderBy(l => l.Ordinal).ToListAsync();
            Check(Lines.Count > 0, "Group not found.");
            Site = Lines[0].Hops.Last().Site;
            Check(Port == null || Port.MuxCard.Mux.SiteId == Site, "Select a port at the arrival site.");
        }
        if (Site == null) return;
        var ids = Lines.Where(l => !l.Released).Select(l => l.Id).ToArray();
        var rows = await db.E1s
            .Where(e => e.Link.SiteFromId == Site || (e.EthernetLaneId != null && ids.Contains(e.EthernetLaneId.Value)))
            .Include(e => e.Link).ThenInclude(l => l.LinkType)
            .Include(e => e.Stm)
            .Include(e => e.ConnectedE1).ThenInclude(e => e!.Link).ThenInclude(l => l.LinkType)
            .Include(e => e.ConnectedE1).ThenInclude(e => e!.Stm)
            .ToListAsync();
        Channels = rows.ToDictionary(e => e.Id);
        var local = rows.Where(e => e.Link.SiteFromId == Site).ToList();
        var sites = local.Select(e => e.Link.SiteToId).Append(Site).Distinct().ToArray();
        var equipment = await ports.Where(p => sites.Contains(p.MuxCard.Mux.SiteId) &&
            (p.StmId != null || (p.MuxCard.Mux.SiteId == Site && p.MuxCard.Category == CardCategory.LTU))).ToListAsync();
        carriers = equipment.Where(p => p.StmId != null && p.MuxCard.Category == CardCategory.STM)
            .ToDictionary(p => p.StmId!.Value);
        Ltus = equipment.Where(p => p.MuxCard.Category == CardCategory.LTU && p.E1Id == null &&
            p.StmId == null && p.Status == MuxPortStatus.Available).ToList();
        var relevant = db.E1s.Where(e => e.Link.SiteFromId == Site || e.Link.SiteToId == Site);
        blocked = (await relevant.Where(e =>
            db.PathEndpoints.Any(x => x.E1Id == e.Id) ||
            db.CustomerConnectionSegments.Any(x => x.E1Id == e.Id) ||
            db.MuxPorts.Any(x => x.E1Id == e.Id) ||
            db.E1s.Any(x => x.JoinE1Id == e.Id)).Select(e => e.Id).ToListAsync()).ToHashSet();
        if (Port != null)
            Assigned = local.Where(e => e.EthernetPortId == Port.Id).OrderBy(Label).ThenBy(e => e.Id).ToList();
        Options = local.Where(e => e.EthernetPortId == null && Usable(e) &&
            (Port == null ? CanForward(e) : Carrier(e)?.MuxCard.MuxId == Port.MuxCard.MuxId))
            .OrderBy(Label).ThenBy(e => e.Id).ToList();

        // Bind the submitted choices to the inventory and group the operator reviewed.
        var versions = db.ChangeTracker.Entries<E1>().Select(x => (x.Entity.Id, x.Entity.Version))
            .Concat(db.ChangeTracker.Entries<MuxPort>().Select(x => (x.Entity.Id, x.Entity.Version)))
            .Concat(Lines.Select(l => (l.Id, l.Version))).OrderBy(x => x.Id);
        var stamp = string.Join("|", versions.Select(v => $"{v.Id}:{Convert.ToHexString(v.Version)}"));
        Token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{port}/{group}/{stamp}")));
    }

    private bool Idle(E1 e) => e.EthernetLaneId == null && e.ConnectionGroupId == null &&
        e.JoinE1Id == null && e.Status == E1OperationalStatus.Available &&
        e.CrossConnectionState == E1CrossConnectionState.Available &&
        e.ConnectionType != E1ConnectionType.Logical && !blocked.Contains(e.Id);

    private bool Resource(E1 e) => e.StmId == null ? e.Link.LinkType.Name == "PDH" :
        e.Link.LinkType.Name == "SDH" && e.Stm?.LinkId == e.LinkId &&
        Carrier(e) is { } p && p.MuxCard.Mux.SiteId == e.Link.SiteFromId &&
        p.Status is MuxPortStatus.Available or MuxPortStatus.Connected;

    private bool Usable(E1 e) => Idle(e) && Resource(e) && e.ConnectedE1 is { } r && Idle(r) &&
        r.ConnectedE1Id == e.Id && r.Link.SiteFromId == e.Link.SiteToId && r.Link.SiteToId == Site &&
        r.Link.ConnectedLinkId == e.LinkId && e.Link.ConnectedLinkId == r.LinkId &&
        e.Link.SiteToId != Site && e.StmId.HasValue == r.StmId.HasValue &&
        (e.StmId == null || (e.Stm!.ConnectedStmId == r.StmId && r.Stm?.ConnectedStmId == e.StmId));

    private bool CanForward(E1 e) => Open && Resource(e.ConnectedE1!) &&
        !Lines[0].Hops.Any(h => h.Site == e.Link.SiteToId);

    public bool CanStart => Required > 0 && Assigned.Count == Required && Free == Required &&
        Assigned.All(e => Resource(e.ConnectedE1!)) &&
        Assigned.Select(e => e.ConnectedE1!.EthernetPortId).Where(id => id != null).Distinct().Count() <= 1 &&
        Assigned.Select(e => e.Link.SiteToId).Distinct().Count() == 1;

    public IEnumerable<E1> Targets(E1 head)
    {
        if (head.EthernetPortId != null)
            return head.EthernetPortId == Port?.Id ? new[] { head } : [];
        if (Port == null) return Options;
        return Assigned.Where(e => IsAvailable(e) &&
            e.ConnectedE1!.EthernetPortId == null);
    }

    public async Task Apply(EthernetCommand cmd)
    {
        Check(Token.Length > 0 && cmd.Token == Token, "Inventory changed. Refresh and review the selections again.");
        if (Lines.Count > 0)
        {
            if (cmd.Operation == "pair") Pair(cmd.Pairs);
            else if (cmd.Operation is "one" or "all")
                await Release(cmd.Operation == "one" ? cmd.Selected ?? Guid.Empty : null);
            else throw new EthernetError("Invalid group operation.");
            return;
        }
        var port = Port ?? throw new EthernetError("Choose a port.");
        Check(cmd.Operation == "remove" || port.Status == MuxPortStatus.Available, "Port is unavailable.");
        switch (cmd.Operation)
        {
            case "configure":
                var n = cmd.Number;
                Check(n > 0 && n % 2 == 0, "Enter a positive even number.");
                var space = n / 2 - Assigned.Count;
                Check(space >= 0, "Release excess assignments before decreasing the number.");
                if (port.EthernetNumber == null || n > port.EthernetNumber)
                    Check(space <= Options.Count, "Not enough eligible E1s on this MUX.");
                Check(cmd.Assign.Length <= space && cmd.Assign.Distinct().Count() == cmd.Assign.Length,
                    "Select distinct E1s within the remaining capacity.");
                if (port.EthernetNumber == null)
                    Check(space > 0 && cmd.Assign.Length == space, $"Select exactly {space} available E1s.");
                foreach (var id in cmd.Assign)
                {
                    var e = Options.SingleOrDefault(e => e.Id == id) ?? throw new EthernetError("E1 is no longer available.");
                    e.EthernetPortId = port.Id;
                }
                port.EthernetNumber = n;
                break;
            case "remove":
                var channel = Assigned.SingleOrDefault(e => e.Id == cmd.Selected)
                    ?? throw new EthernetError("Assignment no longer exists.");
                Check(channel.EthernetLaneId == null && channel.JoinE1Id == null, "Release the path first.");
                channel.EthernetPortId = null;
                break;
            case "start":
                Check(CanStart, "Fully assign the port with free channels reaching one common next site with installed resources.");
                var group = Guid.NewGuid();
                int i = 0;
                foreach (var e in Assigned)
                {
                    var line = new EthernetLane { GroupId = group, Ordinal = ++i, SourceId = port.Id, Source = Name(port) };
                    db.EthernetLanes.Add(line);
                    Take(line, e, "Source");
                    Travel(line, e);
                }
                cmd.Group = group;
                break;
            default: throw new EthernetError("Unknown operation.");
        }
    }

    private void Take(EthernetLane line, E1 e, string operation, MuxPort? ltu = null)
    {
        Check(e.EthernetLaneId == null, "Channel already in use.");
        e.EthernetLaneId = line.Id;
        e.Status = E1OperationalStatus.Connected;
        line.Append(new(e.Link.SiteFromId, e.Id, Label(e), operation, ltu?.Id,
            ltu == null ? null : MuxDisplay.LtuLabel(ltu.MuxCard.Mux.Model, ltu.MuxCard.ShelfNumber,
                ltu.MuxCard.SlotNumber, ltu.PortNumber, ltu.PhysicalStmNumber)));
    }

    private void Travel(EthernetLane line, E1 e)
    {
        var remote = e.ConnectedE1!;
        Take(line, remote, "Arrival");
        line.HeadId = remote.Id;
    }

    private void Pair(List<EthernetPair> pairs)
    {
        Check(Open && pairs.Count == Lines.Count && pairs.Select(p => p.Target).Distinct().Count() == Lines.Count,
            "Choose one distinct target for every active incoming E1. A partially released group cannot advance.");
        if (Port != null)
        {
            Check(Port.Status == MuxPortStatus.Available && Site != Lines[0].Hops.First().Site,
                "Select an available destination at a different site.");
            Check(Assigned.Count(e => Lines.Any(l => l.HeadId == e.Id) ||
                (IsAvailable(e) && e.ConnectedE1!.EthernetPortId == null)) >= Lines.Count,
                "Insufficient reserved destination capacity.");
        }
        string? next = null;
        Guid? arrivalPort = null;
        foreach (var line in Lines)
        {
            var pair = pairs[line.Ordinal - 1];
            Check(pair.Incoming == line.HeadId && Channels.ContainsKey(line.HeadId), "Incoming channel changed.");
            var head = Channels[line.HeadId];
            Check(head.EthernetLaneId == line.Id && head.JoinE1Id == null && head.Link.SiteFromId == Site &&
                head.Status == E1OperationalStatus.Connected && Resource(head) && !blocked.Contains(head.Id),
                "Incoming E1 unavailable.");
            var target = Targets(head).SingleOrDefault(e => e.Id == pair.Target)
                ?? throw new EthernetError("Invalid pairing. Confirm an already reserved arrival itself or select a free eligible channel.");
            if (head != target)
            {
                var ltu = MixedPort(head, target, pair);
                Take(line, target, Port == null ? "Join → outgoing" : "Join → destination", ltu);
                head.JoinE1Id = target.Id;
                target.JoinE1Id = head.Id;
                head.CrossConnectionState = target.CrossConnectionState = E1CrossConnectionState.CrossConnected;
            }
            if (Port == null)
            {
                next ??= target.Link.SiteToId;
                if (target.ConnectedE1!.EthernetPortId is Guid reserved)
                {
                    arrivalPort ??= reserved;
                    Check(arrivalPort == reserved, "Reserved arrivals must belong to one destination port.");
                }
                Check(next == target.Link.SiteToId, "All outgoing channels must reach the same next site.");
                Travel(line, target);
            }
            else
            {
                if (head == target) line.Append(new(Site!, head.Id, Label(head), "Confirmed arrival"));
                line.DestinationId = Port.Id;
                line.Destination = Name(Port);
            }
        }
    }

    private MuxPort? MixedPort(E1 a, E1 b, EthernetPair pair)
    {
        if (a.StmId.HasValue == b.StmId.HasValue) return null;
        var sdh = a.StmId.HasValue ? a : b;
        var mux = Carrier(sdh)!.MuxCard.Mux;
        var port = Ltus.SingleOrDefault(p => p.Id == pair.Ltu && p.MuxCard.MuxId == mux.Id && p.E1Id == null)
            ?? throw new EthernetError("Each SDH/PDH join needs a different free LTU on the SDH MUX.");
        if (mux.Model == MuxModel.Tellab)
        {
            Check(pair.Physical is >= 29 and <= 31 && mux.FirstPhysicalStmNumber != mux.SecondPhysicalStmNumber &&
                mux.FirstPhysicalStmNumber.HasValue && mux.SecondPhysicalStmNumber.HasValue &&
                (pair.Physical == mux.FirstPhysicalStmNumber || pair.Physical == mux.SecondPhysicalStmNumber),
                "Select a configured Tellab physical OP.");
            port.PhysicalStmNumber = pair.Physical;
        }
        port.E1Id = sdh.Id;
        port.Status = MuxPortStatus.Connected;
        return port;
    }

    private async Task Release(Guid? selected)
    {
        var releasing = Lines.Where(l => !l.Released && (selected == null || l.Id == selected)).ToList();
        Check(releasing.Count > 0, "No active path selected.");
        foreach (var line in releasing)
        {
            var owned = Channels.Values.Where(e => e.EthernetLaneId == line.Id).ToDictionary(e => e.Id);
            Check(owned.Keys.ToHashSet().SetEquals(line.Hops.Select(h => h.E1Id)), "Trace changed. Check the group before release.");
            foreach (var hop in line.Hops.Where(h => h.LtuId != null))
            {
                var port = await db.MuxPorts.SingleAsync(p => p.Id == hop.LtuId);
                Check(port.E1Id.HasValue && owned.ContainsKey(port.E1Id.Value), "LTU ownership changed.");
                port.E1Id = null;
                port.PhysicalStmNumber = null;
                port.Status = MuxPortStatus.Available;
            }
            foreach (var e in owned.Values)
            {
                Check(e.ConnectionGroupId == null && (e.JoinE1Id == null || owned.ContainsKey(e.JoinE1Id.Value)),
                    "Conflicting join found. No changes saved.");
                e.JoinE1Id = null;
                e.EthernetLaneId = null;
                e.Status = E1OperationalStatus.Available;
                e.CrossConnectionState = E1CrossConnectionState.Available;
            }
            line.Released = true;
        }
    }
}
