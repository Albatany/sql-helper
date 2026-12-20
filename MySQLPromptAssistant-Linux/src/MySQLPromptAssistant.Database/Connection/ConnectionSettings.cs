using MySqlConnector;

namespace MySQLPromptAssistant.Database.Connection;

/// <summary>Where to read metadata from. The password is passed separately and never stored here, so settings are safe to print.</summary>
public sealed record ConnectionSettings(
    string Host = "127.0.0.1", uint Port = 3306, string? User = null, string? Socket = null, string TlsMode = "Preferred", string? TlsCa = null)
{
    public static readonly string[] TlsModes = ["Disabled", "Preferred", "Required", "VerifyCA", "VerifyFull"];

    internal string ConnectionString(string password) => new MySqlConnectionStringBuilder
    {
        Server = Socket ?? Host,
        ConnectionProtocol = Socket is null ? MySqlConnectionProtocol.Tcp : MySqlConnectionProtocol.Unix,
        Port = Port,
        UserID = User ?? Environment.UserName,
        Password = password,
        SslMode = Enum.Parse<MySqlSslMode>(TlsMode, ignoreCase: true),
        SslCa = TlsCa ?? "",
        Pooling = false,
        ConnectionTimeout = 10,
        DefaultCommandTimeout = 30,
        ApplicationName = "mysql-prompt-assistant",
    }.ConnectionString;
}
