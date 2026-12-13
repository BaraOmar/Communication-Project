using System.Globalization;
using System.Text.RegularExpressions;
using CommunicationProject.Models;

namespace CommunicationProject.Services.Muxes.Import;

public sealed record MuxInstallationReference(
    string MuxName,
    string SiteCode,
    int Shelf,
    int Card,
    int Port,
    string StmNumber,
    string RemoteSiteCode);

public static class MuxInstallationReferenceParser
{
    private static readonly Regex MuxPattern = Pattern(
        @"^(?<site>[0-9]+)-[0-9]+$");

    private static readonly Regex PositionPattern = Pattern(
        @"^(?<mux>.+?)\s*\(\s*" +
        @"(?<shelf>[0-9]+)\s*\.\s*" +
        @"(?<card>[0-9]+)\s*\.\s*" +
        @"(?<port>[0-9]+)\s*\)$");

    private static readonly Regex StmPattern = Pattern(
        @"^(?:STM|OP)\s*\(\s*(?<number>[1-9][0-9]*)\s*\)$");

    private static readonly Regex LinkPattern = Pattern(
        @"^\(\s*(?<from>[0-9]+)\s*-\s*(?<to>[0-9]+)\s*\)$");

    private static Regex Pattern(string expression) => new(
        expression,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    public static MuxInstallationReference? Parse(
        MuxInstallationRow row,
        out string error)
    {
        error = string.Empty;

        string muxName = row.Cells[0].Trim();

        var mux = MuxPattern.Match(muxName);
        var position = PositionPattern.Match(row.Cells[1].Trim());
        var stm = StmPattern.Match(row.Cells[5].Trim());
        var link = LinkPattern.Match(row.Cells[6].Trim());

        if (muxName.Length > 100 || !mux.Success)
        {
            error = "Invalid MUX name. Expected a name such as 005-1.";
            return null;
        }

        if (!position.Success ||
            !position.Groups["mux"].Value.Trim().Equals(
                muxName,
                StringComparison.OrdinalIgnoreCase))
        {
            error = "Invalid physical position or MUX name mismatch.";
            return null;
        }

        if (!ReadPosition(position, "shelf", out int shelf) ||
            !ReadPosition(position, "card", out int card) ||
            !ReadPosition(position, "port", out int port))
        {
            error = "Shelf, card and port must be between 1 and 1000.";
            return null;
        }

        if (!stm.Success ||
            stm.Groups["number"].Value.Length > 20)
        {
            error = row.Cells[5].Contains('/')
                ? "Multiple OP candidates. Keep one OP in Field2."
                : "OP not found. Field2 must contain OP (number).";

            return null;
        }

        if (!link.Success)
        {
            error = "Invalid Link. Expected (### - ###).";
            return null;
        }

        string site = mux.Groups["site"].Value;
        string from = link.Groups["from"].Value;
        string to = link.Groups["to"].Value;

        if (SiteKey(from) == SiteKey(to))
        {
            error = "A link cannot connect a site to itself.";
            return null;
        }

        if (SiteKey(site) != SiteKey(from) &&
            SiteKey(site) != SiteKey(to))
        {
            error = "The link does not include the MUX site.";
            return null;
        }

        string remote = SiteKey(site) == SiteKey(from) ? to : from;

        return new MuxInstallationReference(
            muxName,
            site,
            shelf,
            card,
            port,
            stm.Groups["number"].Value,
            remote);
    }

    public static string SiteKey(string value)
    {
        string normalized = value.Trim().TrimStart('0');

        return normalized.Length == 0 ? "0" : normalized;
    }

    private static bool ReadPosition(
        Match match,
        string group,
        out int value)
    {
        return int.TryParse(
                   match.Groups[group].Value,
                   NumberStyles.None,
                   CultureInfo.InvariantCulture,
                   out value) &&
               value is >= 1 and <= 1000;
    }
}