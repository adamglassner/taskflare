namespace TaskHawk.Server;

/// <summary>
/// Settings that need a restart, from environment variables (TH_*) or appsettings.json ("TaskHawk" section):
/// TH_DATA (data folder), TH_PORT (default 8585), TH_HTTPS_PORT + TH_HTTPS_CERT + TH_HTTPS_CERT_PASSWORD (optional),
/// TH_ADMIN_USERNAME + TH_ADMIN_PASSWORD (create the first admin without the setup page).
/// </summary>
public sealed class ServerConfig
{
    public string DataFolder { get; init; } = "";
    public int Port { get; init; } = 8585;
    public int? HttpsPort { get; init; }
    public string? HttpsCertificate { get; init; }
    public string? HttpsCertificatePassword { get; init; }
    public string? BootstrapAdmin { get; init; }
    public string? BootstrapPassword { get; init; }
    public bool InContainer { get; init; }
    public bool AsService { get; init; }

    public static ServerConfig From(IConfiguration c)
    {
        string? Get(string env, string key) => Environment.GetEnvironmentVariable(env) is { Length: > 0 } v ? v : c[$"TaskHawk:{key}"];
        bool container = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
        string data = Get("TH_DATA", "DataFolder") ?? (container ? "/data" : System.IO.Path.Combine(AppContext.BaseDirectory, "data"));
        return new ServerConfig
        {
            DataFolder = System.IO.Path.IsPathRooted(data) ? data : System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, data)),
            Port = int.TryParse(Get("TH_PORT", "Port"), out int p) ? p : 8585,
            HttpsPort = int.TryParse(Get("TH_HTTPS_PORT", "HttpsPort"), out int hp) ? hp : null,
            HttpsCertificate = Get("TH_HTTPS_CERT", "HttpsCertificate"),
            HttpsCertificatePassword = Get("TH_HTTPS_CERT_PASSWORD", "HttpsCertificatePassword"),
            BootstrapAdmin = Get("TH_ADMIN_USERNAME", "AdminUsername"),
            BootstrapPassword = Get("TH_ADMIN_PASSWORD", "AdminPassword"),
            InContainer = container,
            AsService = Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()
                        || Microsoft.Extensions.Hosting.Systemd.SystemdHelpers.IsSystemdService(),
        };
    }

    public string HowItRuns => InContainer ? "Docker" : AsService ? (OperatingSystem.IsWindows() ? "Windows service" : "systemd service") : "Standalone";
}
