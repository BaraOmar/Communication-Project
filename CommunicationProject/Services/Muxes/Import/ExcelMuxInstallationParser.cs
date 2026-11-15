using CommunicationProject.Models;
using CommunicationProject.ViewModels;

namespace CommunicationProject.Services.Muxes.Import;

public static class ExcelMuxInstallationParser
{
    private static readonly string[] ExpectedHeaders =
    [
        "OMS1664 NAME",
        "PHYSICAL PORT",
        "TYPE",
        "CUSTOMER",
        "CONNECTED TO",
        "Field2",
        "Link"
    ];

    public static MuxInstallationTable Parse(
        ExcelFileUploadItemViewModel file)
    {
        ArgumentNullException.ThrowIfNull(file);

        if (file.Headers.Count != ExpectedHeaders.Length)
        {
            throw new InvalidDataException(
                "The file must contain exactly seven columns.");
        }

        for (int column = 0; column < ExpectedHeaders.Length; column++)
        {
            if (!string.Equals(
                    file.Headers[column]?.Trim(),
                    ExpectedHeaders[column],
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Column {column + 1} must be " +
                    $"'{ExpectedHeaders[column]}'.");
            }
        }

        if (file.Rows.Count > 5000)
        {
            throw new InvalidDataException(
                "Import up to 5000 rows at a time.");
        }

        var table = new MuxInstallationTable
        {
            Headers = file.Headers.ToArray()
        };

        for (int index = 0; index < file.Rows.Count; index++)
        {
            var source = file.Rows[index];

            if (source.All(string.IsNullOrWhiteSpace))
                continue;

            if (source.Count > ExpectedHeaders.Length)
            {
                throw new InvalidDataException(
                    $"Excel row {index + 2} contains extra columns.");
            }

            // Preserve original values and fill missing trailing cells.
            var cells = Enumerable.Range(0, ExpectedHeaders.Length)
                .Select(column =>
                    column < source.Count
                        ? source[column] ?? string.Empty
                        : string.Empty)
                .ToArray();

            if (cells.Any(value => value.Length > 4000))
            {
                throw new InvalidDataException(
                    $"Excel row {index + 2} contains a value " +
                    "longer than 4000 characters.");
            }

            table.Rows.Add(new MuxInstallationRow
            {
                ExcelRow = index + 2,
                Cells = cells
            });
        }

        if (table.Rows.Count == 0)
        {
            throw new InvalidDataException(
                "The file contains no data rows.");
        }

        return table;
    }
}