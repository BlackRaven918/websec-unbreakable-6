using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Unbreakable.Models;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class Message
{
    public int Id { get; set; }

    [Required]
    [StringLength(255, MinimumLength = 1)]
    [Display(Name = "Van")]
    public string Sender { get; set; }

    [Required]
    [StringLength(255, MinimumLength = 1)]
    [Display(Name = "Aan")]
    public string Recipient { get; set; }

    // Sender/Recipient stay immutable: existing HMACs include these display names.
    // Relations use only the subject IDs, scoped to IdentityIssuer.
    [StringLength(255)]
    public string SenderSub { get; set; }

    [StringLength(255)]
    public string RecipientSub { get; set; }

    [StringLength(2048)]
    public string IdentityIssuer { get; set; }

    [Required]
    [StringLength(100)]
    [Display(Name = "Onderwerp")]
    public string Subject { get; set; }

    [Required]
    [StringLength(2000)]
    [Display(Name = "Bericht")]
    public string Body { get; set; }

    [Display(Name = "Verzonden")]
    public DateTime SentAt { get; set; }
}
