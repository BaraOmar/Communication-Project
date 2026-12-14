using System.Data;
using System.Data.Common;
using CommunicationProject.Data;
using CommunicationProject.Models;
using CommunicationProject.Security;
using CommunicationProject.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommunicationProject.Controllers;

[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Operator + "," + AppRoles.Viewer)]
public sealed class EthernetController(CommunicationDbContext db, ILogger<EthernetController> log) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(Guid? port, Guid? group, string? q, bool search = false)
    {
        var batch = new EthernetBatch(db);
        try { await batch.Load(port, group); }
        catch (EthernetError ex)
        {
            TempData["EthernetError"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
        ViewBag.Search = search;
        ViewBag.Query = q;
        ViewBag.Ports = await db.MuxPorts.AsNoTracking().Include(p => p.MuxCard).ThenInclude(c => c.Mux)
            .Where(p => p.MuxCard.Category == CardCategory.Ethernet &&
                (group == null || p.MuxCard.Mux.SiteId == batch.Site))
            .OrderBy(p => p.MuxCard.Mux.SiteId).ThenBy(p => p.MuxCard.Mux.Name)
            .ThenBy(p => p.MuxCard.ShelfNumber).ThenBy(p => p.MuxCard.SlotNumber).ThenBy(p => p.PortNumber)
            .ToListAsync();
        var history = db.EthernetLanes.AsNoTracking().AsQueryable();
        if (port != null)
            history = history.Where(l => l.SourceId == port || l.DestinationId == port ||
                db.E1s.Any(e => e.EthernetLaneId == l.Id && e.EthernetPortId == port));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            var matches = history.Where(l => l.Source.Contains(term) || (l.Destination != null && l.Destination.Contains(term)) ||
                l.Trace.Contains(term) || l.GroupId.ToString().Contains(term) || l.Id.ToString().Contains(term)).Select(l => l.GroupId);
            history = db.EthernetLanes.Where(l => matches.Contains(l.GroupId)).AsNoTracking();
        }
        ViewBag.History = group != null ? new List<EthernetLane>() : await history.OrderBy(l => l.GroupId).ThenBy(l => l.Ordinal).ToListAsync();
        return View(batch);
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = AppRoles.Admin + "," + AppRoles.Operator)]
    public async Task<IActionResult> Save(EthernetCommand command)
    {
        var original = command.Group;
        try
        {
            if (!ModelState.IsValid) throw new EthernetError("Check the number and complete every selection.");
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var batch = new EthernetBatch(db);
            await batch.Load(command.Port, command.Group);
            await batch.Apply(command);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            TempData["EthernetSuccess"] = "Saved the entire operation.";
            return RedirectToAction(nameof(Index), new { group = command.Group, port = command.Group == null ? command.Port : null });
        }
        catch (EthernetError ex) { TempData["EthernetError"] = ex.Message; }
        catch (Exception ex) when (ex is DbUpdateException or DbException)
        {
            log.LogWarning(ex, "Ethernet operation {Operation} failed", command.Operation);
            TempData["EthernetError"] = "Unable to save the batch. Refresh and check channel ownership and capacity.";
        }
        return RedirectToAction(nameof(Index), new { group = original, port = command.Port });
    }
}
