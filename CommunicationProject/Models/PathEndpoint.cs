using System.ComponentModel.DataAnnotations;

namespace CommunicationProject.Models;

public enum PathEndpointRole
{
    Source = 1,
    Destination = 2
}

public class PathEndpoint
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CustomerConnectionId { get; set; }

    public CustomerConnection CustomerConnection { get; set; } = null!;

    [EnumDataType(typeof(PathEndpointRole))]
    public PathEndpointRole Role { get; set; }

    // The local E1 at the source or destination.
    public Guid E1Id { get; set; }

    public E1 E1 { get; set; } = null!;

    // Physical LTU port. Tellab's selected physical STM number
    // remains stored on MuxPort.PhysicalStmNumber.
    public Guid MuxPortId { get; set; }

    public MuxPort MuxPort { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}