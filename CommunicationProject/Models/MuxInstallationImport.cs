using System.ComponentModel.DataAnnotations;

namespace CommunicationProject.Models;

public class MuxInstallationImport
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [StringLength(100)]
    public string SiteId { get; set; } = string.Empty;

    public Site Site { get; set; } = null!;

    [Required]
    [StringLength(255)]
    public string FileName { get; set; } = string.Empty;

    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;

    [Required]
    public string TableJson { get; set; } = string.Empty;
}

// Stored as JSON, not as separate database tables.
public class MuxInstallationTable
{
    public string[] Headers { get; set; } = [];

    public List<MuxInstallationRow> Rows { get; set; } = [];
}

public class MuxInstallationRow
{
    public int ExcelRow { get; set; }

    // Original Excel values, in their original column order.
    public string[] Cells { get; set; } = [];

    public bool Installed { get; set; }

    public string Result { get; set; } = string.Empty;
}