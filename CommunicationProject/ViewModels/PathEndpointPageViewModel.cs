using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.ComponentModel.DataAnnotations;

namespace CommunicationProject.ViewModels;

public enum PathEndpointOperation
{
    [Display(Name = "Start a new path")]
    StartNew = 1,

    [Display(Name = "Assign source of an existing path")]
    StartExisting = 2,

    [Display(Name = "Assign destination of an existing path")]
    EndExisting = 3
}

public class PathEndpointPageViewModel : IValidatableObject
{
    [Required]
    [EnumDataType(typeof(PathEndpointOperation))]
    [Display(Name = "Operation")]
    public PathEndpointOperation? Operation { get; set; }
        = PathEndpointOperation.StartNew;

    [Display(Name = "Customer Path")]
    public Guid? CustomerConnectionId { get; set; }

    [StringLength(200)]
    [Display(Name = "Customer")]
    public string? CustomerName { get; set; }

    [StringLength(100)]
    [Display(Name = "Site")]
    public string? SiteId { get; set; }

    [Required(ErrorMessage = "Select an installed MUX.")]
    [Display(Name = "Installed MUX")]
    public Guid? MuxId { get; set; }

    [Display(Name = "Outgoing STM / PDH Link")]
    public string? ResourceKey { get; set; }

    [Display(Name = "Outgoing E1 / Port")]
    public Guid? E1Id { get; set; }

    [Display(Name = "STM Card / Port")]
    public Guid? StmPortId { get; set; }

    [Required(ErrorMessage = "Select an LTU card and port.")]
    [Display(Name = "LTU Card / Port")]
    public Guid? LtuPortId { get; set; }

    [Range(29, 31)]
    [Display(Name = "Physical VC4")]
    public int? PhysicalStmNumber { get; set; }

    [ValidateNever]
    public string EndpointDescription { get; set; } = string.Empty;

    [ValidateNever]
    public List<SelectListItem> SiteOptions { get; set; } = [];

    [ValidateNever]
    public List<SelectListItem> ConnectionOptions { get; set; } = [];

    [ValidateNever]
    public List<SelectListItem> MuxOptions { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(
        ValidationContext validationContext)
    {
        if (!Operation.HasValue ||
            !Enum.IsDefined(Operation.Value))
        {
            yield break;
        }

        if (Operation == PathEndpointOperation.StartNew)
        {
            if (string.IsNullOrWhiteSpace(CustomerName))
            {
                yield return new ValidationResult(
                    "Enter the customer name.",
                    [nameof(CustomerName)]);
            }

            if (string.IsNullOrWhiteSpace(SiteId))
            {
                yield return new ValidationResult(
                    "Select the source site.",
                    [nameof(SiteId)]);
            }

            if (string.IsNullOrWhiteSpace(ResourceKey))
            {
                yield return new ValidationResult(
                    "Select the outgoing STM or PDH link.",
                    [nameof(ResourceKey)]);
            }

            if (!E1Id.HasValue || E1Id.Value == Guid.Empty)
            {
                yield return new ValidationResult(
                    "Select the outgoing E1 or port.",
                    [nameof(E1Id)]);
            }
        }
        else if (!CustomerConnectionId.HasValue ||
                 CustomerConnectionId.Value == Guid.Empty)
        {
            yield return new ValidationResult(
                "Select an existing customer path.",
                [nameof(CustomerConnectionId)]);
        }

        if (MuxId == Guid.Empty)
        {
            yield return new ValidationResult(
                "Select a valid installed MUX.",
                [nameof(MuxId)]);
        }

        if (LtuPortId == Guid.Empty)
        {
            yield return new ValidationResult(
                "Select a valid LTU port.",
                [nameof(LtuPortId)]);
        }
    }
}