using CommunicationProject.Data;
using CommunicationProject.Models;
using CommunicationProject.Security;
using CommunicationProject.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using static CommunicationProject.Models.E1;
using System.Data;
using CommunicationProject.Services.Muxes;

namespace CommunicationProject.Controllers
{
    [Authorize(
    Roles =
        AppRoles.Admin + "," +
        AppRoles.Operator + "," +
        AppRoles.Viewer)]
    public partial class SearchPathController : Controller
    {
        private readonly CommunicationDbContext _context;

        public SearchPathController(
            CommunicationDbContext context)
        {
            _context = context;
        }
        public async Task<IActionResult> Index1(
    SearchPathViewModel model)
        {
            var result =
                await Index(model);


            if (result is ViewResult viewResult)
            {
                viewResult.ViewName =
                    "Index1";
            }


            return result;
        }

        [HttpGet]
        public async Task<IActionResult> Index(
    SearchPathViewModel model)
        {
            NormalizeFilters(model);

            await LoadFilterOptionsAsync(model);

            if (model.PageNumber < 1)
            {
                model.PageNumber = 1;
            }

            const int pageSize = 10;

            model.PageSize = pageSize;


            /*
             * Load only E1 records that belong to saved paths.
             *
             * We already created an index for PathId IS NOT NULL,
             * so this is efficient.
             */

            var communicationPaths =
    await _context.CommunicationPaths
        .AsNoTracking()
        .Where(path =>
            path.IsActive)

.Include(path => path.Segments)
    .ThenInclude(segment => segment.CommunicationLink)
        .ThenInclude(link => link.LinkType)

        .OrderBy(path =>
            path.CreatedAt)
        .ThenBy(path => path.Id)
        .ToListAsync();




            /*
             * Build connected routes.
             */
            var allResults =
                BuildCommunicationPathResults(
                    communicationPaths);


            /*
             * Site filtering over reusable paths.
             */
            if (!string.IsNullOrWhiteSpace(model.SiteId))
            {
                string siteId =
                    model.SiteId.Trim();

                if (model.SitePosition == "start")
                {
                    allResults = allResults
                        .Where(result =>
                            result.StartSiteId == siteId)
                        .ToList();
                }
                else if (model.SitePosition == "destination")
                {
                    allResults = allResults
                        .Where(result =>
                            result.EndSiteId == siteId)
                        .ToList();
                }
                else
                {
                    allResults = allResults
                        .Where(result =>
                            result.SitePath
                                .Split(
                                    new[] { " → " },
                                    StringSplitOptions.RemoveEmptyEntries)
                                .Any(site =>
                                    site.Equals(
                                        siteId,
                                        StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
            }


            /*
             * Description filtering is now done over the
             * already-built paths instead of querying the huge
             * E1 table again.
             */
            if (!string.IsNullOrWhiteSpace(
                    model.Description))
            {
                string description =
                    model.Description.Trim();

                allResults = allResults
                    .Where(result =>
                        result.Description.Contains(
                            description,
                            StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }


            /*
             * Link filter.
             */
            if (!string.IsNullOrWhiteSpace(
                    model.LinkName))
            {
                string linkName =
                    model.LinkName.Trim();

                allResults = allResults
                    .Where(result =>
                        result.LinkPath
                            .Split(
                                new[] { " → " },
                                StringSplitOptions
                                    .RemoveEmptyEntries)
                            .Any(link =>
                                link.Equals(
                                    linkName,
                                    StringComparison
                                        .OrdinalIgnoreCase)))
                    .ToList();
            }


            model.TotalItems =
                allResults.Count;


            model.TotalPages =
                (int)Math.Ceiling(
                    model.TotalItems /
                    (double)model.PageSize);


            if (model.TotalPages > 0 &&
                model.PageNumber > model.TotalPages)
            {
                model.PageNumber =
                    model.TotalPages;
            }


            model.Results = allResults
                .Skip(
                    (model.PageNumber - 1) *
                    model.PageSize)
                .Take(model.PageSize)
                .ToList();
            var visiblePathIds =
    model.Results
        .Select(result => result.PathId)
        .ToList();

            if (visiblePathIds.Count > 0)
            {
                var customerConnections = await _context.CustomerConnections
                    .AsNoTracking()
                    .Where(connection =>
                        visiblePathIds.Contains(connection.CommunicationPathId))
                    .Include(connection => connection.Customer)

                    .Include(connection => connection.Segments)
                        .ThenInclude(segment => segment.E1)
                            .ThenInclude(e1 => e1.Stm)

                    .Include(connection => connection.Segments)
                        .ThenInclude(segment => segment.E1)
                            .ThenInclude(e1 => e1.Link)

                    .Include(connection => connection.Segments)
                        .ThenInclude(segment => segment.E1)
                            .ThenInclude(e1 => e1.ConnectedE1)
                                .ThenInclude(connectedE1 => connectedE1!.Stm)

                    .Include(connection => connection.Segments)
                        .ThenInclude(segment => segment.E1)
                            .ThenInclude(e1 => e1.ConnectedE1)
                                .ThenInclude(connectedE1 => connectedE1!.Link)

                    .Include(connection => connection.Segments)
                        .ThenInclude(segment => segment.CommunicationPathSegment)
                            .ThenInclude(pathSegment => pathSegment.CommunicationLink)

                    .ToListAsync();

                /*
 * Collect every E1 endpoint needed by the visible
 * customer connections.
 *
 * segment.E1          = endpoint at SiteFrom
 * segment.E1.ConnectedE1 = endpoint at SiteTo
 */
                var relevantE1s =
                    customerConnections
                        .SelectMany(connection =>
                            connection.Segments)
                        .SelectMany(segment =>
                            new E1?[]
                            {
                segment.E1,
                segment.E1.ConnectedE1
                            })
                        .Where(e1 =>
                            e1 != null)
                        .Select(e1 =>
                            e1!)
                        .ToList();


                /*
                 * STM ports are used to display:
                 *
                 * STM 1 (1.Card.Port)
                 */
                var relevantStmIds =
                    relevantE1s
                        .Where(e1 =>
                            e1.StmId.HasValue)
                        .Select(e1 =>
                            e1.StmId!.Value)
                        .Distinct()
                        .ToList();


                /*
                 * E1 ports are used for the final physical
                 * termination:
                 *
                 * LTU (1.Card.Port)
                 */
                var relevantE1Ids =
                    relevantE1s
                        .Select(e1 =>
                            e1.Id)
                        .Distinct()
                        .ToList();


                /*
                 * Load all required physical MUX positions once.
                 *
                 * Do not query MuxPorts individually for every
                 * E1 or STM.
                 */
                var relevantMuxPorts =
                    await _context.MuxPorts
                        .AsNoTracking()

                        .Where(port =>
                            (
                                port.StmId.HasValue &&
                                relevantStmIds.Contains(
                                    port.StmId.Value)
                            )
                            ||
                            (
                                port.E1Id.HasValue &&
                                relevantE1Ids.Contains(
                                    port.E1Id.Value)
                            ))

.Include(port => port.MuxCard)
    .ThenInclude(card => card.Mux)

                        .ToListAsync();


                /*
                 * STM -> physical STM port
                 */
                var stmPortLookup =
                    relevantMuxPorts
                        .Where(port =>
                            port.StmId.HasValue)
                        .ToDictionary(
                            port => port.StmId!.Value,
                            port => port);


                /*
                 * E1 -> physical LTU port
                 *
                 * CardCategory.E1 is treated as LTU
                 * for the Search Path display.
                 */
                var ltuPortLookup =
                    relevantMuxPorts
                        .Where(port =>
                            port.E1Id.HasValue &&
                            port.MuxCard.Category ==
                                CardCategory.LTU)
                        .ToDictionary(
                            port => port.E1Id!.Value,
                            port => port);

                var visibleConnectionIds = customerConnections
    .Select(connection => connection.Id)
    .ToList();

                var savedPathEndpoints = await _context.PathEndpoints
                    .AsNoTracking()
                    .Where(endpoint =>
                        visibleConnectionIds.Contains(endpoint.CustomerConnectionId))
                    .ToListAsync();

                var savedEndpointLookup = savedPathEndpoints
                    .ToDictionary(endpoint =>
                        (endpoint.CustomerConnectionId, endpoint.Role));

                foreach (var result in model.Results)
                {
                    result.Customers =
                        customerConnections
                            .Where(connection =>
                                connection.CommunicationPathId ==
                                result.PathId)

                            .OrderBy(connection =>
                                connection.Customer.Name)

                            .Select(connection =>
                            {
                                var customerSegments =
                                    connection.Segments
                                        .OrderBy(segment =>
                                            segment.CommunicationPathSegment.Order)
                                        .ToList();

                                var crossConnections =
    new List<CustomerPathCrossConnectionViewModel>();

                                string MuxTypeOf(E1 endpoint)
                                {
                                    MuxPort? port = null;

                                    if (endpoint.StmId.HasValue)
                                        stmPortLookup.TryGetValue(endpoint.StmId.Value, out port);

                                    if (port == null)
                                        ltuPortLookup.TryGetValue(endpoint.Id, out port);

                                    if (port == null ||
                                        !MuxStructureRules.IsSupported(port.MuxCard.Mux.Model))
                                    {
                                        return string.Empty;
                                    }

                                    return MuxStructureRules.GetName(port.MuxCard.Mux.Model);
                                }

                                string MuxTypesFor(params E1[] endpoints)
                                {
                                    return string.Join(
                                        " / ",
                                        endpoints.Select(MuxTypeOf)
                                            .Where(name => !string.IsNullOrWhiteSpace(name))
                                            .Distinct());
                                }
                                void ApplyRegisteredEndpoint(
    CustomerPathCrossConnectionViewModel display,
    E1 transportE1,
    PathEndpointRole role)
                                {
                                    if (!savedEndpointLookup.TryGetValue(
                                            (connection.Id, role), out var registration) ||
                                        registration.E1Id != transportE1.Id)
                                    {
                                        return;
                                    }

                                    if (!ltuPortLookup.TryGetValue(
                                            transportE1.Id, out var ltuPort) ||
                                        ltuPort.Id != registration.MuxPortId)
                                    {
                                        return;
                                    }

                                    var card = ltuPort.MuxCard;
                                    var muxModel = card.Mux.Model;

                                    string transportSide =
                                        BuildStmE1Display(transportE1, stmPortLookup);

                                    string ltuSide = BuildLtuDisplay(ltuPort);

                                    display.MuxTypeDisplay =
                                        MuxStructureRules.GetName(muxModel);

                                    display.IsPhysicalTermination = true;
                                    display.SecondLine = string.Empty;

                                    // Preserve Tellab's Main-to-physical VC4 stages.
                                    if (muxModel == MuxModel.Tellab &&
                                        transportE1.StmId.HasValue)
                                    {
                                        string physicalSide =
                                            BuildPhysicalTellabDisplay(transportE1, ltuPort);

                                        display.IncomingSide = transportSide;
                                        display.OutgoingSide = physicalSide;

                                        // No "*" between the physical representation and LTU.
                                        display.SecondLine = $"{physicalSide} {ltuSide}";
                                        return;
                                    }

                                    // Retain the physical VC4 for a direct Tellab PDH endpoint.
                                    if (muxModel == MuxModel.Tellab)
                                    {
                                        ltuSide = MuxDisplay.LtuLabel(
                                            muxModel,
                                            card.ShelfNumber,
                                            card.SlotNumber,
                                            ltuPort.PortNumber,
                                            ltuPort.PhysicalStmNumber);
                                    }

                                    // Identical order for source and destination.
                                    // OutgoingSide stays empty so DisplayText adds no "*".
                                    display.IncomingSide = $"{transportSide} {ltuSide}";
                                    display.OutgoingSide = string.Empty;
                                }
                                // Source: show its registered LTU before the outgoing transport.
                                if (customerSegments.Count > 0)
                                {
                                    var firstSegment = customerSegments[0];
                                    var sourceE1 = firstSegment.E1;

                                    var source = new CustomerPathCrossConnectionViewModel
                                    {
                                        SiteId = firstSegment.CommunicationPathSegment
                                            .CommunicationLink.SiteFromId,

                                        IncomingSide = BuildStmE1Display(
                                            sourceE1, stmPortLookup),

                                        MuxTypeDisplay = MuxTypesFor(sourceE1),
                                        IsSource = true
                                    };

                                    ApplyRegisteredEndpoint(
                                        source,
                                        sourceE1,
                                        PathEndpointRole.Source);

                                    crossConnections.Add(source);
                                }

                                // Intermediate sites.
                                for (int i = 1; i < customerSegments.Count; i++)
                                {
                                    var previousSegment = customerSegments[i - 1];
                                    var currentSegment = customerSegments[i];

                                    var incomingE1 = previousSegment.E1.ConnectedE1;
                                    var outgoingE1 = currentSegment.E1;

                                    if (incomingE1 == null ||
                                        currentSegment.CommunicationPathSegment.Order !=
                                            previousSegment.CommunicationPathSegment.Order + 1 ||
                                        !string.Equals(
                                            previousSegment.CommunicationPathSegment
                                                .CommunicationLink.SiteToId,
                                            currentSegment.CommunicationPathSegment
                                                .CommunicationLink.SiteFromId,
                                            StringComparison.OrdinalIgnoreCase) ||
                                        incomingE1.JoinE1Id != outgoingE1.Id ||
                                        outgoingE1.JoinE1Id != incomingE1.Id)
                                    {
                                        continue;
                                    }

                                    var cross = new CustomerPathCrossConnectionViewModel
                                    {
                                        SiteId = currentSegment.CommunicationPathSegment
                                            .CommunicationLink.SiteFromId,

                                        IncomingSide = BuildStmE1Display(incomingE1, stmPortLookup),
                                        OutgoingSide = BuildStmE1Display(outgoingE1, stmPortLookup),
                                        MuxTypeDisplay = MuxTypesFor(incomingE1, outgoingE1)
                                    };

                                    bool isMixed =
                                        incomingE1.StmId.HasValue != outgoingE1.StmId.HasValue;

                                    if (isMixed)
                                    {
                                        var sdhE1 = incomingE1.StmId.HasValue
                                            ? incomingE1
                                            : outgoingE1;

                                        var pdhE1 = incomingE1.StmId.HasValue
                                            ? outgoingE1
                                            : incomingE1;

                                        ltuPortLookup.TryGetValue(sdhE1.Id, out var ltuPort);

                                        string ltuSide = ltuPort != null
                                            ? BuildLtuDisplay(ltuPort)
                                            : "LTU (Not assigned)";

                                        string pdhSide = BuildStmE1Display(pdhE1, stmPortLookup);

                                        cross.IncomingSide = BuildStmE1Display(sdhE1, stmPortLookup);

                                        if (ltuPort?.MuxCard.Mux.Model == MuxModel.Tellab)
                                        {
                                            string physicalSide =
                                                BuildPhysicalTellabDisplay(sdhE1, ltuPort);

                                            cross.OutgoingSide = physicalSide;

                                            cross.SecondLine =
                                                $"{physicalSide} * {ltuSide} * {pdhSide}";
                                        }
                                        else
                                        {
                                            cross.OutgoingSide = ltuSide;
                                            cross.SecondLine = $"{ltuSide} * {pdhSide}";
                                        }
                                    }

                                    crossConnections.Add(cross);
                                }

                                // Destination: show the registered LTU after the incoming transport.
                                if (customerSegments.Count > 0)
                                {
                                    var lastSegment = customerSegments[^1];
                                    var destinationE1 = lastSegment.E1.ConnectedE1;

                                    if (destinationE1 != null)
                                    {
                                        var destination = new CustomerPathCrossConnectionViewModel
                                        {
                                            SiteId = lastSegment.CommunicationPathSegment
                                                .CommunicationLink.SiteToId,

                                            IncomingSide = BuildStmE1Display(
                                                destinationE1, stmPortLookup),

                                            MuxTypeDisplay = MuxTypesFor(destinationE1),
                                            IsDestination = true
                                        };

                                        ApplyRegisteredEndpoint(
                                            destination,
                                            destinationE1,
                                            PathEndpointRole.Destination);

                                        crossConnections.Add(destination);
                                    }
                                }

                                return new CustomerPathUsageViewModel
                                {
                                    CustomerConnectionId =
                                        connection.Id,
                                    StatusEndpoints =
        BuildStatusEndpoints(
            connection,
            stmPortLookup),


                                    ManageE1Id =
    customerSegments.Count > 0
        ? customerSegments[0].E1Id
        : null,

                                    CustomerName =
                                        connection.Customer.Name,

                                    Description =
                                        connection.Description,

                                    IsActive =
                                        connection.IsActive,

                                    OperationalStatus =
    customerSegments.Count > 0
        ? customerSegments[0].E1.Status
        : null,
                                    CrossConnections =
    crossConnections,

                                    StartSiteId =
                                        customerSegments.Count > 0
                                            ? customerSegments[0]
                                                .CommunicationPathSegment
                                                .CommunicationLink
                                                .SiteFromId
                                            : string.Empty,

                                    DestinationSiteId =
                                        customerSegments.Count > 0
                                            ? customerSegments[^1]
                                                .CommunicationPathSegment
                                                .CommunicationLink
                                                .SiteToId
                                            : string.Empty,

                                    E1s =
                                        customerSegments
                                            .Select(segment =>
                                                new CustomerPathE1ViewModel
                                                {
                                                    CustomerConnectionSegmentId =
    segment.Id,

                                                    E1Id =
    segment.E1Id,
                                                    SegmentOrder =
                                                        segment
                                                            .CommunicationPathSegment
                                                            .Order,

                                                    SiteFrom =
                                                        segment
                                                            .CommunicationPathSegment
                                                            .CommunicationLink
                                                            .SiteFromId,

                                                    SiteTo =
                                                        segment
                                                            .CommunicationPathSegment
                                                            .CommunicationLink
                                                            .SiteToId,

                                                    StmNumber = segment.E1.Stm?.Number ?? "Direct (PDH)",

                                                    E1Number =
                                                        segment.E1.E1Number
                                                            .ToString()
                                                })
                                            .ToList()
                                };
                            })
                            .ToList();
                }
            }

            return View(model);
        }

        private static void NormalizeFilters(
            SearchPathViewModel model)
        {
            model.Description =
                string.IsNullOrWhiteSpace(
                    model.Description)
                    ? null
                    : model.Description.Trim();

            model.LinkName =
                string.IsNullOrWhiteSpace(
                    model.LinkName)
                    ? null
                    : model.LinkName.Trim();

            model.SiteId =
                string.IsNullOrWhiteSpace(
                    model.SiteId)
                    ? null
                    : model.SiteId.Trim();


            model.SitePosition =
                model.SitePosition
                    ?.Trim()
                    .ToLowerInvariant()
                switch
                {
                    "start" =>
                        "start",

                    "destination" =>
                        "destination",

                    _ =>
                        "anywhere"
                };
        }

        private async Task LoadFilterOptionsAsync(
            SearchPathViewModel model)
        {
            /*
             * Distinct removes the duplicate directional
             * record for each logical link.
             */
            var linkChoices = await _context.CommunicationLinks
                .AsNoTracking()
                .OrderByDescending(link => link.IsPrimary)
                .ThenBy(link => link.SiteFromId)
                .ThenBy(link => link.SiteToId)
                .Select(link => new { link.Name, link.SiteFromId, link.SiteToId })
                .ToListAsync();

            model.LinkOptions = linkChoices
                .DistinctBy(link => link.Name, StringComparer.OrdinalIgnoreCase)
                .Select(link => new SelectListItem
                {
                    Value = link.Name,
                    Text = CommunicationLink.FormatDisplayName(
                        link.Name, link.SiteFromId, link.SiteToId)
                })
                .OrderBy(option => option.Text)
                .ToList();

            model.SiteOptions =
                await _context.Sites
                    .AsNoTracking()
                    .OrderBy(site => site.Id)
                    .Select(site =>
                        new SelectListItem
                        {
                            Value = site.Id,
                            Text = site.Id +
                                   " - " +
                                   site.Name
                        })
                    .ToListAsync();
        }


        [HttpGet]
        [Authorize(Roles = "Admin,Operator")]
        public async Task<IActionResult> AddCustomer(Guid pathId)
        {
            var path = await _context.CommunicationPaths
                .AsNoTracking()
                .Include(path => path.Segments)
                    .ThenInclude(segment =>
                        segment.CommunicationLink)
                .FirstOrDefaultAsync(path =>
                    path.Id == pathId);

            if (path == null)
            {
                return NotFound();
            }
            var orderedSegments =
    path.Segments
        .OrderBy(segment => segment.Order)
        .ToList();

            var pathSiteIds =
    orderedSegments
        .Select(segment =>
            segment.CommunicationLink.SiteFromId)
        .ToList();

            if (orderedSegments.Count > 0)
            {
                pathSiteIds.Add(
                    orderedSegments[^1]
                        .CommunicationLink.SiteToId);
            }

            var model = new AddCustomerToPathViewModel
            {
                PathId = path.Id,

                PathDisplay = string.Join(
                    " → ",
                    pathSiteIds),

                PathSites =
                    pathSiteIds
                        .Select(siteId =>
                            new SelectListItem
                            {
                                Value = siteId,
                                Text = siteId
                            })
                        .ToList()
            };

            var usedE1Ids =
    await _context.CustomerConnectionSegments
        .AsNoTracking()
        .Select(segment => segment.E1Id)
        .ToListAsync();

            foreach (var segment in path.Segments
                         .OrderBy(segment => segment.Order))
            {
                var availableE1s =
    await _context.E1s
        .AsNoTracking()
        .Where(e1 =>
e1.LinkId ==
    segment.CommunicationLinkId &&

            e1.ConnectedE1Id != null &&

            e1.Status ==
                E1OperationalStatus.Available &&

            e1.ConnectedE1!.Status ==
                E1OperationalStatus.Available &&

            e1.CrossConnectionState ==
                E1CrossConnectionState.Available &&

            e1.ConnectedE1.CrossConnectionState ==
                E1CrossConnectionState.Available &&

            e1.ConnectionGroupId == null &&

            e1.ConnectedE1.ConnectionGroupId == null &&

            !usedE1Ids.Contains(e1.Id) &&

            !usedE1Ids.Contains(
                e1.ConnectedE1Id.Value))
        .OrderBy(e1 => e1.E1Number)
.Select(e1 =>
    new SelectListItem
    {
        Value = e1.Id.ToString(),
        Text = e1.Stm == null
    ? $"Direct (PDH) — E1 {e1.E1Number}"
    : $"OP {e1.Stm.Number} — E1 {e1.E1Number}"
    })
        .ToListAsync();

                model.Segments.Add(
                    new CustomerPathSegmentInputViewModel
                    {
                        CommunicationPathSegmentId =
                            segment.Id,

                        Order =
                            segment.Order,

                        SiteFrom =
                            segment.CommunicationLink.SiteFromId,

                        SiteTo =
                            segment.CommunicationLink.SiteToId,

                        AvailableE1s = availableE1s
                    });
            }

            return View(model);
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,Operator")]
        public async Task<IActionResult> AddCustomer(
    AddCustomerToPathViewModel model)
        {
            string customerName =
                model.CustomerName?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(customerName))
            {
                return BadRequest("Customer name is required.");
            }

            var path = await _context.CommunicationPaths
                .Include(path => path.Segments)
                    .ThenInclude(segment =>
                        segment.CommunicationLink)
                .FirstOrDefaultAsync(path =>
                    path.Id == model.PathId);

            if (path == null)
            {
                return NotFound();
            }

            var orderedPathSegments =
                path.Segments
                    .OrderBy(segment => segment.Order)
                    .ToList();

            var pathSiteIds =
                orderedPathSegments
                    .Select(segment =>
                        segment.CommunicationLink.SiteFromId)
                    .ToList();

            if (orderedPathSegments.Count > 0)
            {
                pathSiteIds.Add(
                    orderedPathSegments[^1]
                        .CommunicationLink.SiteToId);
            }


            int startIndex =
                pathSiteIds.IndexOf(model.StartSiteId);

            int destinationIndex =
                pathSiteIds.IndexOf(model.DestinationSiteId);


            if (startIndex < 0 ||
                destinationIndex < 0)
            {
                return BadRequest(
                    "The selected sites do not belong to this path.");
            }

            if (startIndex >= destinationIndex)
            {
                return BadRequest(
                    "The destination site must come after the start site.");
            }


            var requiredPathSegments =
                orderedPathSegments
                    .Skip(startIndex)
                    .Take(destinationIndex - startIndex)
                    .ToList();


            var requiredSegmentIds =
                requiredPathSegments
                    .Select(segment => segment.Id)
                    .ToHashSet();


            var postedRequiredSegments =
                model.Segments
                    .Where(segment =>
                        requiredSegmentIds.Contains(
                            segment.CommunicationPathSegmentId))
                    .ToList();


            if (postedRequiredSegments.Count !=
                requiredPathSegments.Count)
            {
                return BadRequest(
                    "One or more required path segments are missing.");
            }


            if (postedRequiredSegments.Any(segment =>
                    !segment.E1Id.HasValue))
            {
                return BadRequest(
                    "Select an E1 for every segment between the start and destination sites.");
            }


            var selectedE1Ids =
                postedRequiredSegments
                    .Select(segment =>
                        segment.E1Id!.Value)
                    .ToList();


            if (selectedE1Ids.Distinct().Count() !=
                selectedE1Ids.Count)
            {
                return BadRequest(
                    "The same E1 cannot be used twice.");
            }

            if (selectedE1Ids.Distinct().Count() !=
                selectedE1Ids.Count)
            {
                return BadRequest(
                    "The same E1 cannot be used twice.");
            }

            await using var transaction =
                await _context.Database
                    .BeginTransactionAsync(
                        IsolationLevel.Serializable);

            try
            {
                var selectedE1s =
                    await _context.E1s
                        .Include(e1 => e1.Stm)
                            .ThenInclude(stm => stm.Link)
                        .Include(e1 => e1.ConnectedE1)
                        .Where(e1 =>
                            selectedE1Ids.Contains(e1.Id))
                        .ToListAsync();

                if (selectedE1s.Count !=
                    selectedE1Ids.Count)
                {
                    return BadRequest(
                        "One or more selected E1s no longer exist.");
                }

                var selectedPairIds = selectedE1s
    .Select(e1 => e1.Id)
    .Concat(selectedE1s
        .Where(e1 => e1.ConnectedE1Id.HasValue)
        .Select(e1 => e1.ConnectedE1Id!.Value))
    .Distinct()
    .ToList();

                if (await _context.PathEndpoints.AnyAsync(endpoint =>
                        selectedPairIds.Contains(endpoint.E1Id)))
                {
                    return BadRequest(
                        "A selected E1 is already assigned as a physical source or destination.");
                }

                foreach (var postedSegment in postedRequiredSegments)
                {
                    var pathSegment =
                        orderedPathSegments
                            .FirstOrDefault(segment =>
                                segment.Id ==
                                postedSegment
                                    .CommunicationPathSegmentId);

                    var e1 =
                        selectedE1s
                            .FirstOrDefault(item =>
                                item.Id ==
                                postedSegment.E1Id);

                    if (pathSegment == null ||
                        e1 == null)
                    {
                        return BadRequest(
                            "Invalid path segment or E1.");
                    }

                    if (e1.LinkId !=
                        pathSegment.CommunicationLinkId)
                    {
                        return BadRequest(
                            $"The selected E1 does not belong to " +
                            $"segment {pathSegment.Order}.");
                    }

                    if (e1.ConnectionType !=
                            E1ConnectionType.Physical ||
                        e1.ConnectedE1 == null)
                    {
                        return BadRequest(
                            "Only physical connected E1s can be used.");
                    }

                    if (e1.Status !=
                            E1OperationalStatus.Available ||
                        e1.ConnectedE1.Status !=
                            E1OperationalStatus.Available ||

                        e1.CrossConnectionState !=
                            E1CrossConnectionState.Available ||
                        e1.ConnectedE1.CrossConnectionState !=
                            E1CrossConnectionState.Available ||

                        e1.ConnectionGroupId.HasValue ||
                        e1.ConnectedE1.ConnectionGroupId.HasValue)
                    {
                        return BadRequest(
                            $"E1 {e1.E1Number} is no longer available.");
                    }
                }

                var customer =
                    await _context.Customers
                        .FirstOrDefaultAsync(customer =>
                            customer.Name == customerName);

                if (customer == null)
                {
                    customer = new Customer
                    {
                        Id = Guid.NewGuid(),
                        Name = customerName,
                        IsActive = true
                    };

                    _context.Customers.Add(customer);
                }

                Guid connectionGroupId =
                    Guid.NewGuid();

                var customerConnection =
                    new CustomerConnection
                    {
                        Id = Guid.NewGuid(),
                        CustomerId = customer.Id,
                        CommunicationPathId = path.Id,
                        ConnectionGroupId = connectionGroupId,
                        IsActive = true,
                        CreatedAt = DateTime.Now
                    };

                _context.CustomerConnections.Add(
                    customerConnection);

                // Existing cross-connections at intermediate sites.
                E1? previousDirectionalE1 = null;

                foreach (var pathSegment in
                         requiredPathSegments)
                {
                    var postedSegment =
                        model.Segments
                            .First(segment =>
                                segment
                                    .CommunicationPathSegmentId ==
                                pathSegment.Id);

                    var e1 =
                        selectedE1s
                            .First(item =>
                                item.Id ==
                                postedSegment.E1Id!.Value);

                    var connectedE1 =
                        e1.ConnectedE1!;

                    e1.ConnectionGroupId =
                        connectionGroupId;

                    connectedE1.ConnectionGroupId =
                        connectionGroupId;

                    e1.Status =
                        E1OperationalStatus.Connected;



                    connectedE1.Status =
                        E1OperationalStatus.Connected;

                    // Initially leave both ends open.
                    // The intermediate joins below close the appropriate ends.
                    e1.CrossConnectionState =
                        E1CrossConnectionState.ExtendExistingPath;

                    connectedE1.CrossConnectionState =
                        E1CrossConnectionState.ExtendExistingPath;

                    if (previousDirectionalE1 != null)
                    {
                        var incomingAtSite =
                            previousDirectionalE1
                                .ConnectedE1!;

                        incomingAtSite.JoinE1Id =
                            e1.Id;

                        e1.JoinE1Id =
                            incomingAtSite.Id;

                        incomingAtSite.CrossConnectionState =
                            E1CrossConnectionState.CrossConnected;

                        e1.CrossConnectionState =
                            E1CrossConnectionState.CrossConnected;
                    }

                    _context.CustomerConnectionSegments.Add(
                        new CustomerConnectionSegment
                        {
                            Id = Guid.NewGuid(),

                            CustomerConnectionId =
                                customerConnection.Id,

                            CommunicationPathSegmentId =
                                pathSegment.Id,

                            E1Id =
                                e1.Id
                        });

                    previousDirectionalE1 = e1;
                }

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                TempData["SuccessMessage"] =
                    $"Customer {customerName} added to the path successfully.";

                return RedirectToAction(nameof(Index));
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,Operator")]
        public async Task<IActionResult> ReleaseCustomerE1(
    Guid customerConnectionSegmentId)
        {
            await using var transaction =
                await _context.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable);

            try
            {
                var targetSegment =
                    await _context.CustomerConnectionSegments
                        .Include(segment =>
                            segment.CustomerConnection)
                        .Include(segment =>
                            segment.CommunicationPathSegment)
                        .Include(segment =>
                            segment.E1)
                            .ThenInclude(e1 =>
                                e1.ConnectedE1)
                        .FirstOrDefaultAsync(segment =>
                            segment.Id ==
                            customerConnectionSegmentId);

                if (targetSegment == null)
                {
                    await transaction.RollbackAsync();
                    return NotFound();
                }

                var customerConnection =
                    targetSegment.CustomerConnection;

                var connectionSegments =
                    await _context.CustomerConnectionSegments
                        .Where(segment =>
                            segment.CustomerConnectionId ==
                            customerConnection.Id)
                        .Include(segment =>
                            segment.CommunicationPathSegment)
                        .Include(segment =>
                            segment.E1)
                            .ThenInclude(e1 =>
                                e1.ConnectedE1)
                        .OrderBy(segment =>
                            segment.CommunicationPathSegment.Order)
                        .ToListAsync();

                int targetIndex =
                    connectionSegments.FindIndex(segment =>
                        segment.Id ==
                        customerConnectionSegmentId);

                if (targetIndex < 0)
                {
                    await transaction.RollbackAsync();
                    return NotFound();
                }

                var leftSegments =
                    connectionSegments
                        .Take(targetIndex)
                        .ToList();

                var rightSegments =
                    connectionSegments
                        .Skip(targetIndex + 1)
                        .ToList();

                var releasedE1 =
                    targetSegment.E1;

                var releasedConnectedE1 =
                    releasedE1.ConnectedE1;

                if (releasedConnectedE1 == null)
                {
                    await transaction.RollbackAsync();

                    TempData["ErrorMessage"] =
                        "The connected physical E1 could not be found.";

                    return RedirectToAction(nameof(Index));
                }

                /*
 * Find the E1 endpoints cross-connected to either
 * side of the released physical E1 pair.
 */
                var releasedPairIdsForJoins =
                    new[]
                    {
        releasedE1.Id,
        releasedConnectedE1.Id
                    };

                var joinedEndpointIds =
                    new List<Guid>();

                if (releasedE1.JoinE1Id.HasValue)
                {
                    joinedEndpointIds.Add(
                        releasedE1.JoinE1Id.Value);
                }

                if (releasedConnectedE1.JoinE1Id.HasValue)
                {
                    joinedEndpointIds.Add(
                        releasedConnectedE1.JoinE1Id.Value);
                }

                var adjacentEndpoints =
                    await _context.E1s
                        .Where(e1 =>
                            !releasedPairIdsForJoins.Contains(e1.Id) &&
                            (
                                joinedEndpointIds.Contains(e1.Id) ||
                                (
                                    e1.JoinE1Id.HasValue &&
                                    releasedPairIdsForJoins.Contains(
                                        e1.JoinE1Id.Value)
                                )
                            ))
                        .ToListAsync();

                await MuxRelease.ReleaseLtuAssignmentsAsync(
    _context,
    new[] { releasedE1, releasedConnectedE1! },
    adjacentEndpoints);

                foreach (var endpoint in adjacentEndpoints)
                {
                    endpoint.JoinE1Id = null;

                    endpoint.CrossConnectionState =
                        E1CrossConnectionState.ExtendExistingPath;
                }



                /*
                 * Release only the selected physical pair.
                 * ConnectedE1Id remains because it describes
                 * the permanent physical pairing.
                 */
                releasedE1.Status =
                    E1OperationalStatus.Available;

                releasedE1.ConnectionGroupId = null;
                releasedE1.JoinE1Id = null;

                releasedE1.CrossConnectionState =
                    E1CrossConnectionState.Available;


                releasedConnectedE1.Status =
                    E1OperationalStatus.Available;

                releasedConnectedE1.ConnectionGroupId = null;
                releasedConnectedE1.JoinE1Id = null;

                releasedConnectedE1.CrossConnectionState =
                    E1CrossConnectionState.Available;


                

                if (leftSegments.Count == 0 &&
                    rightSegments.Count == 0)
                {
                    _context.CustomerConnections.Remove(
                        customerConnection);
                }
                else
                {
                    _context.CustomerConnectionSegments.Remove(
                        targetSegment);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                TempData["SuccessMessage"] =
                    "Only the selected physical E1 pair was released.";

                return RedirectToAction(nameof(Index));
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        private static string BuildStmE1Display(
    E1 e1,
    IReadOnlyDictionary<Guid, MuxPort> stmPortLookup)
        {
            if (!e1.StmId.HasValue)
                return $"{e1.Link.DisplayName} Port {e1.E1Number}";

            if (!stmPortLookup.TryGetValue(e1.StmId.Value, out var port))
            {
                return $"OP {e1.Stm?.Number} (Not installed) " +
                       $"({e1.E1Number})";
            }

            var card = port.MuxCard;

            return MuxDisplay.PathEndpoint(
                card.Mux.Model,
                card.ShelfNumber,
                card.SlotNumber,
                port.PortNumber,
                e1.E1Number);
        }

        private static string BuildLtuDisplay(MuxPort port)
        {
            var card = port.MuxCard;

            return MuxDisplay.LtuLabel(
                card.Mux.Model,
                0,
                card.SlotNumber,
                port.PortNumber);
        }

        private static string BuildPhysicalTellabDisplay(
            E1 associatedE1,
            MuxPort ltuPort)
        {
            if (!ltuPort.PhysicalStmNumber.HasValue)
                return $"VC4 (Not assigned) ({associatedE1.E1Number})";

            // Convert the configured STM number once.
            int vc4 = ltuPort.PhysicalStmNumber.Value - 1;

            return $"VC4 {vc4} ({associatedE1.E1Number})";
        }



        private static List<PathSearchResultViewModel>
    BuildCommunicationPathResults(
        List<CommunicationPath> paths)
        {
            var results =
                new List<PathSearchResultViewModel>();

            foreach (var path in paths)
            {
                var segments =
                    path.Segments
                        .OrderBy(segment =>
                            segment.Order)
                        .ToList();

                if (segments.Count == 0)
                {
                    continue;
                }

                var siteIds =
                    segments
                        .Select(segment =>
                            segment.CommunicationLink.SiteFromId)
                        .ToList();

                siteIds.Add(
                    segments[^1]
                        .CommunicationLink
                        .SiteToId);

                var linkNames =
                    segments
                        .Select(segment =>
                            segment.CommunicationLink.Name)
                        .ToList();

                results.Add(
                    new PathSearchResultViewModel
                    {
                        PathId =
                            path.Id,

                        Description =
                            path.Description ??
                            string.Empty,

                        StartSiteId =
                            siteIds[0],

                        EndSiteId =
                            siteIds[^1],

                        SitePath =
                            string.Join(
                                " → ",
                                siteIds),

                        LinkPath =
                            string.Join(
                                " → ",
                                linkNames),

                        LinkTypes = segments
    .Select(segment => segment.CommunicationLink.LinkType.Name)
    .ToList(),

                        LinkCount =
                            segments.Count
                    });
            }

            for (int index = 0;
                 index < results.Count;
                 index++)
            {
                results[index].PathNumber =
                    index + 1;
            }

            return results;
        }
    }
}