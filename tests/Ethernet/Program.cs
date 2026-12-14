using CommunicationProject.Data;
using CommunicationProject.Models;
using CommunicationProject.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System.Data;

using var con = new SqliteConnection("Data Source=:memory:");
con.Open();
var opt = new DbContextOptionsBuilder<CommunicationDbContext>().UseSqlite(con).Options;
using var db = new CommunicationDbContext(opt);
// SQLite has no SQL Server rowversion. Supply random initial tokens for this isolated test.
var schema = db.Database.GenerateCreateScript().Replace("\"Version\" BLOB NOT NULL", "\"Version\" BLOB NOT NULL DEFAULT (randomblob(8))");
db.Database.ExecuteSqlRaw(schema);
var type = new LinkType { Id = Guid.NewGuid(), Name = "SDH" };
var mux = new Dictionary<string, Mux>();
var eth = new Dictionary<string, Guid>();
MuxPort Port(string site, CardCategory cat, Guid? stm = null)
{
    var c = new MuxCard { Id = Guid.NewGuid(), Mux = mux[site], Category = cat, SlotNumber = mux[site].Cards.Count + 1, EthernetPrefix = cat == CardCategory.Ethernet ? "LAN" : null };
    var p = new MuxPort { Id = Guid.NewGuid(), MuxCard = c, PortNumber = 1, StmId = stm };
    db.Add(p); return p;
}
foreach (var s in new[] { "A", "B", "C", "D", "E", "F" })
{
    mux[s] = new Mux { Id = Guid.NewGuid(), Site = new Site { Id = s, Name = s, Location = s }, Name = s, Model = MuxModel.Oms800 };
    eth[s] = Port(s, CardCategory.Ethernet).Id;
}
var channels = new Dictionary<string, List<Guid>>();
foreach (var edge in new[] { "AB", "BC", "CD", "DE", "FD" })
{
    var links = new List<CommunicationLink>(); var ops = new List<Stm>(); var es = new List<E1>();
    foreach (var key in new[] { edge, new string(edge.Reverse().ToArray()) })
    {
        var l = new CommunicationLink { Id = Guid.NewGuid(), SiteFromId = key[..1], SiteToId = key[1..], LinkType = type, Name = edge, IsPrimary = edge == key };
        var op = new Stm { Id = Guid.NewGuid(), Link = l, Number = "1" };
        db.Add(op); links.Add(l); ops.Add(op); Port(key[..1], CardCategory.STM, op.Id);
        channels[key] = [];
        for (int i = 1; i <= 3; i++)
        {
            var e = new E1 { Id = Guid.NewGuid(), Stm = op, Link = l, E1Number = "1.1." + i }; db.Add(e); es.Add(e); channels[key].Add(e.Id);
        }
    }
    db.SaveChanges();
    for (int j = 0; j < 2; j++) { links[j].ConnectedLinkId = links[1 - j].Id; ops[j].ConnectedStmId = ops[1 - j].Id; }
    for (int j = 0; j < 6; j++) es[j].ConnectedE1Id = es[(j + 3) % 6].Id;
    db.SaveChanges();
}
db.ChangeTracker.Clear();
void Assert(bool good) { if (!good) throw new Exception("failed assertion"); }
async Task Run(EthernetCommand cmd, bool fail = false)
{
    db.ChangeTracker.Clear();
    using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
    var b = new EthernetBatch(db); await b.Load(cmd.Port, cmd.Group);
    if (cmd.Token == "") cmd.Token = b.Token;
    try { await b.Apply(cmd); db.SaveChanges(); Assert(!fail); tx.Commit(); Console.WriteLine("PASS " + cmd.Operation); }
    catch (EthernetError e) when (fail) { Console.WriteLine("REJECT " + e.Message); tx.Rollback(); }
    finally { db.ChangeTracker.Clear(); }
}
var ab = channels["AB"]; var de = channels["DE"];
await Run(new() { Operation = "configure", Port = eth["A"], Number = 4, Assign = [ab[0]] }, true);
await Run(new() { Operation = "configure", Port = eth["A"], Number = 3, Assign = [ab[0]] }, true);
await Run(new() { Operation = "configure", Port = eth["A"], Number = 4, Assign = [ab[0], ab[0]] }, true);
await Run(new() { Operation = "configure", Port = eth["A"], Number = 4, Assign = ab.Take(2).ToArray() });
await Run(new() { Operation = "configure", Port = eth["A"], Number = 2 }, true);
await Run(new() { Operation = "configure", Port = eth["D"], Number = 2, Assign = [de[0]] });
var stale = new EthernetBatch(db);
await stale.Load(eth["A"], null);
db.Database.ExecuteSqlInterpolated($"UPDATE E1s SET Version = randomblob(8) WHERE Id = {ab[0]}");
await Run(new() { Operation = "start", Port = eth["A"], Token = stale.Token }, true);
var start = new EthernetCommand { Operation = "start", Port = eth["A"] }; await Run(start);
var g = start.Group;
await Run(new() { Operation = "remove", Port = eth["A"], Selected = ab[0] }, true);
EthernetCommand Pair(string a, string b, Guid? p = null) => new() { Operation = "pair", Group = g, Port = p, Pairs = [new(channels[a][0], channels[b][1], null, null), new(channels[a][1], channels[b][0], null, null)] };
var partialBatch = Pair("BA", "BC");
partialBatch.Pairs.RemoveAt(1);
await Run(partialBatch, true);
var bad = Pair("BA", "BC"); bad.Pairs[1] = bad.Pairs[0]; await Run(bad, true);
bad = Pair("BA", "BC"); bad.Pairs[1] = bad.Pairs[1] with { Target = Guid.NewGuid() }; await Run(bad, true);
Assert(db.E1s.Count(x => x.JoinE1Id != null) == 0);
await Run(Pair("BA", "BC"));
var c = Pair("CB", "CD"); c.Pairs.Reverse(); await Run(c);
await Run(Pair("DC", "DE", eth["D"]), true);
Assert(db.E1s.Count(x => x.JoinE1Id != null) == 8);
await Run(new() { Operation = "configure", Port = eth["D"], Number = 6, Assign = [de[1], de[2]] });
await Run(Pair("DC", "DE", eth["D"]));
Assert(db.E1s.Count(x => x.JoinE1Id != null) == 12);
var fd = channels["FD"][0];
await Run(new() { Operation = "configure", Port = eth["F"], Number = 2, Assign = [fd] });
var second = new EthernetCommand { Operation = "start", Port = eth["F"] }; await Run(second);
await Run(new() { Operation = "pair", Group = second.Group, Port = eth["D"], Pairs = [new(channels["DF"][0], de[2], null, null)] });
await Run(new() { Operation = "one", Group = g, Selected = db.EthernetLanes.First(l => l.GroupId == g).Id });
Assert(db.E1s.Count(x => x.JoinE1Id != null) == 8);
await Run(new() { Operation = "all", Group = g });
Assert(db.E1s.Count(x => x.JoinE1Id != null) == 2 && db.E1s.Count(x => x.EthernetPortId != null) == 6);
await Run(new() { Operation = "remove", Port = eth["A"], Selected = ab[0] });
await Run(new() { Operation = "start", Port = eth["A"] }, true);
await Run(new() { Operation = "configure", Port = eth["A"], Number = 2 });
await Run(new() { Operation = "configure", Port = eth["B"], Number = 2, Assign = [channels["BA"][1]] });
var direct = new EthernetCommand { Operation = "start", Port = eth["A"] }; await Run(direct);
await Run(new() { Operation = "pair", Group = direct.Group, Port = eth["B"], Pairs = [new(channels["BA"][1], channels["BA"][1], null, null)] });
await Run(new() { Operation = "all", Group = direct.Group });
// A mixed transport path uses a dedicated LTU at each transition.
await Run(new() { Operation = "remove", Port = eth["B"], Selected = channels["BA"][1] });
var pdh = new LinkType { Id = Guid.NewGuid(), Name = "PDH" };
var xy = new CommunicationLink { Id = Guid.NewGuid(), SiteFromId = "B", SiteToId = "E", LinkType = pdh, Name = "BE", IsPrimary = true };
var yx = new CommunicationLink { Id = Guid.NewGuid(), SiteFromId = "E", SiteToId = "B", LinkType = pdh, Name = "BE" };
var x = new E1 { Id = Guid.NewGuid(), Link = xy, E1Number = "1" };
var y = new E1 { Id = Guid.NewGuid(), Link = yx, E1Number = "1" };
db.AddRange(x, y);
foreach (var site in new[] { "B", "E" }) mux[site] = db.Muxes.Include(m => m.Cards).Single(m => m.SiteId == site);
var left = Port("B", CardCategory.LTU);
var right = Port("E", CardCategory.LTU);
db.SaveChanges();
xy.ConnectedLinkId = yx.Id; yx.ConnectedLinkId = xy.Id;
x.ConnectedE1Id = y.Id; y.ConnectedE1Id = x.Id;
db.SaveChanges();
await Run(new() { Operation = "remove", Port = eth["D"], Selected = de[0] });
var endpoint = channels["ED"][0];
await Run(new() { Operation = "configure", Port = eth["E"], Number = 2, Assign = [endpoint] });
var mixed = new EthernetCommand { Operation = "start", Port = eth["A"] };
await Run(mixed);
var head = channels["BA"][1];
await Run(new() { Operation = "pair", Group = mixed.Group, Pairs = [new(head, x.Id, null, null)] }, true);
await Run(new() { Operation = "pair", Group = mixed.Group, Pairs = [new(head, x.Id, left.Id, null)] });
await Run(new() { Operation = "pair", Group = mixed.Group, Port = eth["E"], Pairs = [new(y.Id, endpoint, right.Id, null)] });
Assert(db.MuxPorts.Count(p => p.E1Id != null) == 2);
await Run(new() { Operation = "all", Group = mixed.Group });
Assert(db.MuxPorts.Count(p => p.E1Id != null) == 0);
Console.WriteLine("ALL PASS");
