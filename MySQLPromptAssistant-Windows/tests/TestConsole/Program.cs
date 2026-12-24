using System.Runtime.CompilerServices;
using MySQLPromptAssistant.WindowsTerminal.ConPtyHost;
using TestConsole;

[assembly: DisableRuntimeMarshalling]

// Small programs that the tests run inside a console. None of this is part of a package.
return args switch
{
    ["helper", var questions, var answers] => Helper.Run(questions, answers),
    ["shell", var questions, var answers, .. var command] => Shell.Run(questions, answers, command),
    ["host", .. var arguments] => ScriptedAssistant.RunHost(arguments),
    ["rahasia"] => ScriptedAssistant.AskSecrets(),
    ["anak"] => FakeClient.AnotherProgram(),
    ["--version"] => FakeClient.Version(),
    _ => FakeClient.Run(args),
};
