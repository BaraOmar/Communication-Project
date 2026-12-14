using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CommunicationProject.Models;

// One row per source channel. Retain the ordered trace after equipment is freed.
[Index(nameof(GroupId), nameof(Ordinal), IsUnique = true)]
public class EthernetLane
{
    // Store searchable Unicode names. Razor encodes the labels when rendering.
    private static readonly JsonSerializerOptions TraceOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GroupId { get; set; }
    public int Ordinal { get; set; }
    public Guid SourceId { get; set; }
    public string Source { get; set; } = "";
    public Guid? DestinationId { get; set; }
    public string? Destination { get; set; }
    public Guid HeadId { get; set; }
    public bool Released { get; set; }
    [Timestamp] public byte[] Version { get; set; } = [];
    public string Trace { get; set; } = "[]";
    [NotMapped] public List<EthernetHop> Hops => JsonSerializer.Deserialize<List<EthernetHop>>(Trace)!;
    public void Append(EthernetHop hop)
    {
        var steps = Hops;
        steps.Add(hop);
        Trace = JsonSerializer.Serialize(steps, TraceOptions);
    }
}

public record EthernetHop(string Site, Guid E1Id, string Label, string Operation,
    Guid? LtuId = null, string? Ltu = null);
