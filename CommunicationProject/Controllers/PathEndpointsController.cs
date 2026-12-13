using CommunicationProject.Data;
using CommunicationProject.Models;
using CommunicationProject.Security;
using CommunicationProject.Services.CommunicationPaths;
using CommunicationProject.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CommunicationProject.Controllers;

[Authorize(Roles = AppRoles.Admin + "," + AppRoles.Operator)]
public partial class PathEndpointsController : Controller
{
    private readonly CommunicationDbContext _context;
    private readonly PathEndpointService _endpoints;
    private readonly ILogger<PathEndpointsController> _logger;

    private static readonly MuxModel[] EligibleModels =
    [
        MuxModel.Oms1600,
        MuxModel.Oms1200,
        MuxModel.Oms800,
        MuxModel.Spo1410,
        MuxModel.Tellab
    ];

    public PathEndpointsController(
        CommunicationDbContext context,
        PathEndpointService endpoints,
        ILogger<PathEndpointsController> logger)
    {
        _context = context;
        _endpoints = endpoints;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        PathEndpointOperation operation = PathEndpointOperation.StartNew,
        Guid? customerConnectionId = null,
        CancellationToken ct = default)
    {
        if (!Enum.IsDefined(operation))
            return BadRequest();

        var model = new PathEndpointPageViewModel
        {
            Operation = operation,
            CustomerConnectionId = customerConnectionId
        };

        await PopulateAsync(model, ct);

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(
        [Bind(Prefix = "")] PathEndpointPageViewModel model,
        CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            try
            {
                var target = await _endpoints.SaveAsync(model, ct);

                TempData["SuccessMessage"] =
                    target.Role == PathEndpointRole.Source
                        ? "Source LTU assigned. The opposite open end can be extended."
                        : "Destination LTU assigned. The path is physically terminated.";

                return RedirectToAction(
                    "Index",
                    "SearchPath",
                    new
                    {
                        SiteId = target.SiteId,
                        SitePosition = "anywhere"
                    });
            }
            catch (InvalidDataException exception)
            {
                _context.ChangeTracker.Clear();
                ModelState.AddModelError(string.Empty, exception.Message);
            }
            catch (DbUpdateException exception)
            {
                _context.ChangeTracker.Clear();

                _logger.LogWarning(
                    exception,
                    "Could not save path endpoint assignment.");

                ModelState.AddModelError(
                    string.Empty,
                    "The assignment could not be saved. " +
                    "The E1 or LTU port may have been assigned by another user.");
            }
        }

        await PopulateAsync(model, ct);

        return View(model);
    }

    private async Task<PathEndpointTarget?> PopulateAsync(
        PathEndpointPageViewModel model,
        CancellationToken ct)
    {
        PathEndpointTarget? resolvedTarget = null;

        model.SiteOptions = await _context.Sites
            .AsNoTracking()
            .Where(site => _context.Muxes.Any(mux =>
                mux.SiteId == site.Id &&
                EligibleModels.Contains(mux.Model) &&
                mux.Cards.Any(card => card.Category == CardCategory.LTU)))
            .OrderBy(site => site.Id)
            .Select(site => new SelectListItem
            {
                Value = site.Id,
                Text = site.Id + " — " + site.Name
            })
            .ToListAsync(ct);

        var role = model.Operation == PathEndpointOperation.EndExisting
            ? PathEndpointRole.Destination
            : PathEndpointRole.Source;

        var connections = await _context.CustomerConnections
            .AsNoTracking()
            .Where(connection =>
                connection.IsActive &&
                connection.Customer.IsActive &&
                connection.CommunicationPath.IsActive &&
                connection.Segments.Any() &&
                !_context.PathEndpoints.Any(endpoint =>
                    endpoint.CustomerConnectionId == connection.Id &&
                    endpoint.Role == role))
            .OrderBy(connection => connection.Customer.Name)
            .ThenByDescending(connection => connection.CreatedAt)
            .Select(connection => new
            {
                connection.Id,
                CustomerName = connection.Customer.Name,
                PathName = connection.CommunicationPath.Name
            })
            .ToListAsync(ct);

        model.ConnectionOptions = connections
            .Select(connection => new SelectListItem
            {
                Value = connection.Id.ToString(),
                Text = $"{connection.CustomerName} — {connection.PathName} " +
                       $"[{connection.Id.ToString("N")[..8]}]"
            })
            .ToList();

        if (model.Operation != PathEndpointOperation.StartNew &&
            model.CustomerConnectionId.HasValue)
        {
            try
            {
                var target = await _endpoints.GetTargetAsync(
                    model.CustomerConnectionId.Value, role, ct);

                resolvedTarget = target;

                model.SiteId = target.SiteId;

                model.EndpointDescription =
                    $"Site {target.SiteId} — {target.E1.Link.DisplayName} — " +
                    $"E1/Port {target.E1.E1Number}";
            }
            catch (InvalidDataException exception)
            {
                model.SiteId = null;
                model.EndpointDescription = string.Empty;
                ModelState.AddModelError(string.Empty, exception.Message);
            }
        }

        var muxes = await _context.Muxes
            .AsNoTracking()
            .Where(mux =>
                mux.SiteId == model.SiteId &&
                EligibleModels.Contains(mux.Model) &&
                mux.Cards.Any(card =>
                    card.Category == CardCategory.LTU))
            .OrderBy(mux => mux.Name)
            .Select(mux => new
            {
                mux.Id,
                mux.Name
            })
            .ToListAsync(ct);

        // Convert GUIDs to text after materializing the query.
        model.MuxOptions = muxes
            .Select(mux => new SelectListItem
            {
                Value = mux.Id.ToString(),
                Text = mux.Name
            })
            .ToList();

        return resolvedTarget;
    }
}