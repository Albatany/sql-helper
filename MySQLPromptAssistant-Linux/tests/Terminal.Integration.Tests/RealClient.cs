using MySQLPromptAssistant.Tests.Shared;

namespace MySQLPromptAssistant.Terminal.Integration.Tests;

/// <summary>The complete application with the genuine mysql client and a private server. Skipped when MySQL is not installed.</summary>
public abstract class RealClient(DisposableMySql server) : IClassFixture<DisposableMySql>
{
    protected const string CtrlG = "\a", CtrlC = "\x03", CtrlD = "\x04", Escape = "\e", Enter = "\r";

    protected void RequireServer() => Assert.SkipWhen(server.SkipReason is not null, server.SkipReason ?? "");

    protected string[] Arguments => ["launch", $"--mysql-path={DisposableMySql.Client}", $"--db-socket={server.Socket}", "--db-user=uji", "--db-name=perusahaan"];

    protected AppSession Launch(ushort columns = 200)
    {
        StartLog();
        var app = new AppSession(AppSession.App, Arguments, columns);
        LogIn(app);
        return app;
    }

    protected void StartLog()
    {
        RequireServer();
        server.Execute("SET GLOBAL general_log = OFF; TRUNCATE mysql.general_log; SET GLOBAL log_output = 'TABLE'; SET GLOBAL general_log = ON;");
    }

    protected static void LogIn(AppSession app)
    {
        app.Expect("membaca skema");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("Skema perusahaan");
        app.Expect("Enter password: ");
        app.Send(DisposableMySql.Password + Enter);
        app.Expect("mysql> ");
    }

    protected static void Ask(AppSession app, string request)
    {
        app.Send(CtrlG);
        app.Expect(" ~> ");
        app.Send(request + Enter);
    }

    /// <summary>Statements the server has really received, according to its own log.</summary>
    protected int Executed(string fragment) => int.Parse(server.Execute(
        $"SELECT COUNT(*) FROM mysql.general_log WHERE user_host LIKE 'uji%' AND CONVERT(argument USING utf8mb4) LIKE '%{fragment.Replace("'", "''")}%'"));
}
