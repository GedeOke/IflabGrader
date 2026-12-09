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

    private static readonly string[] LogoPixels =
    [
        "WW...WWWWWWW...RR.",
        "WW..WWWWWWWWW.RRR.",
        "WW..WW...RR..RRR..",
        "WW..WW...RRR.RR...",
        "WW..WW....RRRR....",
        "WW..WW.....RR.....",
        "WW..WW............",
        "WW..WW...WWWWWW...",
        "WW..WW...WWWWWW...",
        "WW..WW.......WW...",
        "WW..WWWWWWWWWWW...",
        "WW...WWWWWWWWW...."
    ];

    public static string BuildPixelLogoMarkup()
    {
        var lines = new List<string>(LogoPixels.Length / 2);
        for (var r = 0; r < LogoPixels.Length; r += 2)
        {
            var topRow = LogoPixels[r];
            var botRow = LogoPixels[r + 1];
            var sb = new System.Text.StringBuilder();

            for (var c = 0; c < topRow.Length; c++)
            {
                var t = topRow[c];
                var b = botRow[c];
                if (t == '.' && b == '.')
                {
                    sb.Append(' ');
                }
                else if (t == b)
                {
                    sb.Append(t == 'R' ? "[red]█[/]" : "[white]█[/]");
                }
                else if (b == '.')
                {
                    sb.Append(t == 'R' ? "[red]▀[/]" : "[white]▀[/]");
                }
                else if (t == '.')
                {
                    sb.Append(b == 'R' ? "[red]▄[/]" : "[white]▄[/]");
                }
                else
                {
                    var fg = t == 'R' ? "red" : "white";
                    var bg = b == 'R' ? "red" : "white";
                    sb.Append($"[{fg} on {bg}]▀[/]");
                }
            }

            lines.Add(sb.ToString());
        }

        return string.Join('\n', lines);
    }

    public static void RenderHeader(string commandName, string assistantName, string detail)
    {
        var grid = new Grid();
        grid.AddColumn(new GridColumn().NoWrap().PadRight(3));
        grid.AddColumn(new GridColumn());

        var logo = BuildPixelLogoMarkup();

        var info = string.Join('\n',
            string.Empty,
            $"[bold white]iflab-grader[/] [red bold]{Markup.Escape(AppVersion)}[/] [grey]|[/] [white]{Markup.Escape(commandName)}[/]",
            $"[grey]Asisten :[/] {Markup.Escape(assistantName)}",
            $"[grey]Info    :[/] {Markup.Escape(detail)}",
            string.Empty,
            "[grey]────────────────────────────────────────────────────────[/]");

        grid.AddRow(new Markup(logo), new Markup(info));
        AnsiConsole.Write(grid);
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
