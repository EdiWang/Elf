using System.Text.Json.Serialization;

namespace Elf.App.Auth;

public class LocalAccountSettings
{
    [JsonIgnore]
    public Guid Id { get; internal set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid SetupRevision { get; init; }

    public string Username { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public string TotpSecret { get; set; } = string.Empty;

    public bool IsTotpEnabled { get; set; }

    [JsonIgnore]
    public bool IsTotpConfigured =>
        IsTotpEnabled && !string.IsNullOrWhiteSpace(TotpSecret);
}
