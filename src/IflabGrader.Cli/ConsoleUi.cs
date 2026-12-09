using System.Reflection;
using IflabGrader.Core.Domain;
using Spectre.Console;

namespace IflabGrader.Cli;

public static class ConsoleUi
{
    public static string AppVersion { get; } = ResolveAppVersion();

    private static string ResolveAppVersion()
    {
        var raw = Assembly.GetEntryAssembly()
            ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
            ?? "1.0.0";
        var plusIdx = raw.IndexOf('+');
        var clean = plusIdx > 0 ? raw[..plusIdx] : raw;
        return clean.StartsWith('v') ? clean : $"v{clean}";
    }

    public static void RenderHeader(string commandName, string assistantName, string detail)
    {
        AnsiConsole.Write(new Rule($"[cyan bold]iflab-grader {Markup.Escape(AppVersion)}[/] [grey]|[/] [cyan]{Markup.Escape(commandName)}[/]").LeftJustified());
        AnsiConsole.MarkupLine($"[grey]Asisten: {Markup.Escape(assistantName)} | {Markup.Escape(detail)}[/]");
        AnsiConsole.WriteLine();
    }

    public static void RenderEmptyState(string reason, string nextCommand)
    {
        var panel = new Panel(
            $"{Markup.Escape(reason)}\n[grey]Langkah berikutnya:[/] [cyan]{Markup.Escape(nextCommand)}[/]")
        {
            Header = new PanelHeader(" Tidak Ada Data "),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Grey)
        };
        AnsiConsole.Write(panel);
    }

    public static void RenderErrorState(string title, string message, string nextAction)
    {
        var panel = new Panel(
            $"[red]{Markup.Escape(message)}[/]\n[grey]Tindakan:[/] {Markup.Escape(nextAction)}")
        {
            Header = new PanelHeader($" {Markup.Escape(title)} "),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Red)
        };
        AnsiConsole.Write(panel);
    }

    public static void RenderWarnings(IReadOnlyList<string> warnings)
    {
        if (warnings.Count == 0)
        {
            return;
        }

        AnsiConsole.WriteLine();
        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Yellow)
            .AddColumn(new TableColumn("[yellow]Peringatan[/]"));

        foreach (var w in warnings)
        {
            table.AddRow(Markup.Escape(w));
        }

        AnsiConsole.Write(table);
    }

    public static string FormatWorkStatus(StudentWorkStatus status) => status switch
    {
        StudentWorkStatus.NeedsAiGrading => "[cyan]Perlu Nilai AI[/]",
        StudentWorkStatus.NeedsAutoZero => "[yellow]Auto-Zero (0)[/]",
        StudentWorkStatus.AwaitingDeadline => "[grey]Tunggu Deadline[/]",
        StudentWorkStatus.SyncToSheetOnly => "[yellow]Sync ke Sheet[/]",
        StudentWorkStatus.ConflictSheetOnly => "[red]Konflik Sheet[/]",
        StudentWorkStatus.AlreadyGraded => "[green]Sudah Dinilai[/]",
        StudentWorkStatus.UnmatchedStudent => "[red]Tidak Cocok[/]",
        _ => Markup.Escape(status.ToString())
    };

    public static string FormatMatchStatus(MatchStatus status) => status switch
    {
        MatchStatus.Verified => "[green]Verified[/]",
        MatchStatus.NpmMismatchWarning => "[yellow]NPM Mismatch[/]",
        MatchStatus.NameMismatchWarning => "[yellow]Nama Mismatch[/]",
        MatchStatus.Unmatched => "[red]Unmatched[/]",
        _ => Markup.Escape(status.ToString())
    };
}
