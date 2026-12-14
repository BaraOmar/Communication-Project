using System.Data;
using CommunicationProject.Data;
using CommunicationProject.Models;
using Microsoft.EntityFrameworkCore;

namespace CommunicationProject.Services.Muxes;

internal static class MuxDeletion
{
    public static async Task<Mux?> DeleteAsync(
        CommunicationDbContext context,
        Guid muxId,
        string siteId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        var mux = await context.Muxes
            .Include(item => item.Cards)
                .ThenInclude(card => card.Ports)
            .SingleOrDefaultAsync(
                item => item.Id == muxId && item.SiteId == siteId,
                cancellationToken);

        if (mux == null)
            return null;

        if (await context.MuxPorts.AnyAsync(p => p.MuxCard.MuxId == muxId &&
            context.E1s.Any(e => (e.EthernetPortId != null || e.EthernetLaneId != null) &&
                (e.EthernetPortId == p.Id || e.Id == p.E1Id || (p.StmId != null && e.StmId == p.StmId))), cancellationToken))
            throw new EthernetError("Release Ethernet paths and reservations on this MUX first.");

        // PathEndpoints requires a MUX port. Remove only the physical
        // terminations on the selected MUX and keep the customer path intact.
        var terminations = await context.PathEndpoints
            .Where(endpoint => endpoint.MuxPort.MuxCard.MuxId == mux.Id)
            .ToListAsync(cancellationToken);

        context.PathEndpoints.RemoveRange(terminations);
        context.MuxPorts.RemoveRange(mux.Cards.SelectMany(card => card.Ports));
        context.MuxCards.RemoveRange(mux.Cards);
        context.Muxes.Remove(mux);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return mux;
    }
}
