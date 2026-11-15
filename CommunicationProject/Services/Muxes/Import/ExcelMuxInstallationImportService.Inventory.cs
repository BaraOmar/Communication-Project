using CommunicationProject.Models;
using Microsoft.EntityFrameworkCore;

namespace CommunicationProject.Services.Muxes.Import;

public sealed partial class ExcelMuxInstallationImportService
{
    private async Task<(Stm? Stm, string Error)> EnsureStmAsync(
        string siteId,
        MuxInstallationReference reference,
        CancellationToken ct)
    {
        string remoteKey = MuxInstallationReferenceParser.SiteKey(
            reference.RemoteSiteCode);

        var siteIds = await _context.Sites
            .Select(site => site.Id)
            .ToListAsync(ct);

        var remoteMatches = siteIds.Where(id =>
                MuxInstallationReferenceParser.SiteKey(id) == remoteKey)
            .ToList();

        if (remoteMatches.Count > 1)
        {
            return (
                null,
                "Multiple site IDs match the remote site.");
        }

        string remoteSiteId;

        if (remoteMatches.Count == 1)
        {
            remoteSiteId = remoteMatches[0];
        }
        else
        {
            remoteSiteId = reference.RemoteSiteCode;

            if (remoteSiteId.Length > 100)
            {
                return (null, "Remote site ID is too long.");
            }

            // Placeholder details can be edited from Sites afterward.
            _context.Sites.Add(new Site
            {
                Id = remoteSiteId,
                Name = $"Imported site {Guid.NewGuid():N}",
                Location = "Not specified"
            });

            await _context.SaveChangesAsync(ct);
        }

        // Load both directions. Do not create another pair if
        // matching SDH links already exist.
        var links = await _context.CommunicationLinks
            .Include(link => link.LinkType)
            .Where(link =>
                (link.SiteFromId == siteId &&
                 link.SiteToId == remoteSiteId) ||
                (link.SiteFromId == remoteSiteId &&
                 link.SiteToId == siteId))
            .ToListAsync(ct);

        var sdhLinks = links.Where(link =>
                link.LinkType.Name.Equals(
                    "SDH",
                    StringComparison.OrdinalIgnoreCase))
            .ToList();

        var localLinks = sdhLinks.Where(link =>
                link.SiteFromId == siteId)
            .ToList();

        var remoteLinks = sdhLinks.Where(link =>
                link.SiteFromId == remoteSiteId)
            .ToList();

        CommunicationLink localLink;
        CommunicationLink remoteLink;

        if (sdhLinks.Count == 0)
        {
            var linkTypes = await _context.LinkTypes
                .ToListAsync(ct);

            var matchingTypes = linkTypes.Where(type =>
                    type.Name.Equals(
                        "SDH",
                        StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matchingTypes.Count > 1)
            {
                return (null, "Multiple SDH link types exist.");
            }

            var sdhType = matchingTypes.SingleOrDefault();

            if (sdhType == null)
            {
                sdhType = new LinkType
                {
                    Id = Guid.NewGuid(),
                    Name = "SDH"
                };

                _context.LinkTypes.Add(sdhType);

                await _context.SaveChangesAsync(ct);
            }

            // The spreadsheet identifies endpoints, not a unique link name.
            // Generate a name rather than guessing L.H, T.N, or AVIATE.
            string name = $"Imported SDH {Guid.NewGuid():N}";

            localLink = new CommunicationLink
            {
                Id = Guid.NewGuid(),
                Name = name,
                LinkTypeId = sdhType.Id,
                SiteFromId = siteId,
                SiteToId = remoteSiteId,
                IsPrimary = true,
                AllowDuplicateName = false
            };

            remoteLink = new CommunicationLink
            {
                Id = Guid.NewGuid(),
                Name = name,
                LinkTypeId = sdhType.Id,
                SiteFromId = remoteSiteId,
                SiteToId = siteId,
                IsPrimary = false,
                AllowDuplicateName = false
            };

            _context.CommunicationLinks.AddRange(
                localLink,
                remoteLink);

            // Insert first, then connect reciprocal foreign keys.
            await _context.SaveChangesAsync(ct);

            localLink.ConnectedLinkId = remoteLink.Id;
            remoteLink.ConnectedLinkId = localLink.Id;

            await _context.SaveChangesAsync(ct);
        }
        else
        {
            if (localLinks.Count != 1 || remoteLinks.Count != 1)
            {
                return (
                    null,
                    "Multiple or incomplete SDH links match these sites. " +
                    "Select or repair the link first.");
            }

            localLink = localLinks[0];
            remoteLink = remoteLinks[0];

            if (localLink.ConnectedLinkId != remoteLink.Id ||
                remoteLink.ConnectedLinkId != localLink.Id)
            {
                return (
                    null,
                    "The existing SDH link pair is not connected reciprocally.");
            }
        }

        string number = reference.StmNumber;

        var existing = await _context.Stms
            .Where(stm =>
                (stm.LinkId == localLink.Id ||
                 stm.LinkId == remoteLink.Id) &&
                stm.Number == number)
            .ToListAsync(ct);

        if (existing.Count > 0)
        {
            var local = existing.SingleOrDefault(
                stm => stm.LinkId == localLink.Id);

            var remote = existing.SingleOrDefault(
                stm => stm.LinkId == remoteLink.Id);

            if (local == null ||
                remote == null ||
                local.ConnectedStmId != remote.Id ||
                remote.ConnectedStmId != local.Id)
            {
                return (
                    null,
                    "An incomplete STM pair already exists. Repair it first.");
            }

            return (local, string.Empty);
        }

        // Create exactly the requested STM number, not every
        // preceding number. Each side receives 63 E1 channels.
        var inventory = _inventoryFactory.Create(
            localLink.Id,
            remoteLink.Id,
            1);

        foreach (var stm in inventory.Stms)
        {
            stm.Number = number;
        }

        _context.Stms.AddRange(inventory.Stms);
        _context.E1s.AddRange(inventory.E1s);

        // Avoid circular foreign-key insertion errors.
        await _context.SaveChangesAsync(ct);

        inventory.ConnectReciprocalRecords();

        await _context.SaveChangesAsync(ct);

        var createdLocalStm = inventory.Stms.Single(
            stm => stm.LinkId == localLink.Id);

        return (createdLocalStm, string.Empty);
    }
}