using System.ComponentModel.DataAnnotations;
using MailKit.Security;

namespace Notification.Infrastructure.Email;

/// <summary>
/// The mail server Notification sends through (configuration section <c>Smtp</c>). In compose that is the message
/// sandbox (<c>message-sandbox:1025</c>, plain SMTP, no credentials); locally <c>localhost:11025</c>.
/// </summary>
public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";

    [Required]
    public string Host { get; set; } = "localhost";

    [Range(1, 65535)]
    public int Port { get; set; } = 1025;

    /// <summary>
    /// <c>None</c> (plain, the sandbox), <c>StartTlsWhenAvailable</c>, <c>StartTls</c> or <c>SslOnConnect</c>.
    /// </summary>
    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.None;

    /// <summary>The sender, as an RFC 5322 mailbox (<c>Name &lt;address&gt;</c> or a bare address).</summary>
    [Required]
    public string From { get; set; } = "Wallet <no-reply@wallet.example>";

    /// <summary>Optional. When set, the client authenticates (any credentials work with the sandbox).</summary>
    public string? Username { get; set; }

    /// <summary>A secret: set it with user-secrets or <c>Smtp__Password</c>, never in appsettings.</summary>
    public string? Password { get; set; }

    /// <summary>Connect, send and quit must finish within this time, or the attempt fails (and is retried).</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}
