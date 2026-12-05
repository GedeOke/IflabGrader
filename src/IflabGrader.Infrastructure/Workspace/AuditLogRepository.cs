using System.Text.Json;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;

namespace IflabGrader.Infrastructure.Workspace;

public sealed class AuditLogRepository : IAuditLogRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _logPath;

    public AuditLogRepository(AntigravitySettings agy)
    {
        var root = Path.Combine(agy.WorkspaceRoot, agy.ProjectName);
        _logPath = Path.Combine(root, "push-log.jsonl");
    }

    public async Task<bool> IsAlreadyPushedAsync(int assignId, int userId, CancellationToken ct = default)
    {
        if (!File.Exists(_logPath))
        {
            return false;
        }

        var lines = await File.ReadAllLinesAsync(_logPath, ct);
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var entry = JsonSerializer.Deserialize<PushAuditEntry>(line, JsonOptions);
            if (entry is not null && entry.AssignId == assignId && entry.UserId == userId && entry.MoodlePushed && entry.SheetPushed)
            {
                return true;
            }
        }

        return false;
    }

    public async Task AppendAsync(PushAuditEntry entry, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(_logPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
        await File.AppendAllTextAsync(_logPath, line, ct);
    }
}
