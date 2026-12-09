using System.Reflection;
using System.Text;
using IflabGrader.Core.Domain;
using Spectre.Console;

namespace IflabGrader.Cli;

public static class ConsoleUi
{
    public static string AppVersion { get; } = ResolveAppVersion();
    public static string ExeName { get; } = ResolveExeName();

    public static Style HighlightStyle { get; } = new(decoration: Decoration.Bold | Decoration.Invert);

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

    private static string ResolveExeName()
    {
        var procPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(procPath))
        {
            var fileName = Path.GetFileName(procPath);
            if (!string.IsNullOrWhiteSpace(fileName)
                && !fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                && !fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                return fileName;
            }
        }

        return "IflabGrader.Cli.exe";
    }

    public static string BuildPixelLogoMarkup()
    {
        var lines = new List<string>(LogoPixels.Length / 2);
        for (var r = 0; r < LogoPixels.Length; r += 2)
        {
            var topRow = LogoPixels[r];
            var botRow = LogoPixels[r + 1];
            var sb = new StringBuilder();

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
                    sb.Append(t == 'R' ? "[red]█[/]" : "[bold]█[/]");
                }
                else if (b == '.')
                {
                    sb.Append(t == 'R' ? "[red]▀[/]" : "[bold]▀[/]");
                }
                else if (t == '.')
                {
                    sb.Append(b == 'R' ? "[red]▄[/]" : "[bold]▄[/]");
                }
                else
                {
                    var fg = t == 'R' ? "red" : "default";
                    var bg = b == 'R' ? "red" : "default";
                    sb.Append($"[{fg} on {bg}]▀[/]");
                }
            }

            lines.Add(sb.ToString());
        }

        return string.Join('\n', lines);
    }

    public static void RenderHeader(string commandName, string assistantName, string detail, bool showLogo = true)
    {
        if (!showLogo)
        {
            RenderSectionRule($"iflab-grader {AppVersion} | {commandName}");
            AnsiConsole.MarkupLine($"[grey]Asisten: {Markup.Escape(assistantName)} | {Markup.Escape(detail)}[/]");
            AnsiConsole.WriteLine();
            return;
        }

        var grid = new Grid();
        grid.AddColumn(new GridColumn().NoWrap().PadRight(3));
        grid.AddColumn(new GridColumn());

        var logo = BuildPixelLogoMarkup();

        var info = string.Join('\n',
            string.Empty,
            $"[bold]iflab-grader[/] [red bold]{Markup.Escape(AppVersion)}[/] [grey]|[/] [bold]{Markup.Escape(commandName)}[/]",
            $"[grey]Asisten :[/] {Markup.Escape(assistantName)}",
            $"[grey]Info    :[/] {Markup.Escape(detail)}",
            string.Empty,
            "[grey]────────────────────────────────────────────────────────[/]");

        grid.AddRow(new Markup(logo), new Markup(info));
        AnsiConsole.Write(grid);
        AnsiConsole.WriteLine();
    }

    public static void RenderSectionRule(string title)
    {
        var rule = new Rule($"[bold]{Markup.Escape(title)}[/]")
        {
            Justification = Justify.Left,
            Style = new Style(Color.Grey)
        };
        AnsiConsole.Write(rule);
    }

    public static void RenderEmptyState(string reason, string nextCommand)
    {
        var panel = new Panel(
            $"{Markup.Escape(reason)}\n[grey]Langkah berikutnya:[/] [bold]{Markup.Escape(nextCommand)}[/]")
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
        StudentWorkStatus.NeedsAiGrading => "[bold]Perlu Nilai AI[/]",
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
