namespace AcademyApi.Infrastructure.Logging;

/// <summary>
/// Plain-file diagnostics: one folder per feature section, one file per day —
/// <c>logs/{section}/yyyy-MM-dd.log</c> (plus <c>logs/errors/…</c> for every failure).
/// Writing must never break a request, so every failure here is swallowed.
/// Disabled under the "Testing" environment so test runs don't litter the project.
/// </summary>
public class SectionFileLogger
{
    private readonly string _root;
    private readonly bool _enabled;
    private readonly object _sync = new();

    public SectionFileLogger(IHostEnvironment env)
    {
        _root = Path.Combine(env.ContentRootPath, "logs");
        _enabled = !env.IsEnvironment("Testing");
    }

    public void Write(string section, string message)
    {
        if (!_enabled) return;
        try
        {
            var dir = Path.Combine(_root, Sanitize(section));
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd}.log");
            lock (_sync)
            {
                File.AppendAllText(file, message + Environment.NewLine);
            }
        }
        catch
        {
            // logging must never take a request down (e.g. missing write permission on the host)
        }
    }

    private static string Sanitize(string section)
    {
        var safe = string.Concat(section.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_'));
        return safe.Length == 0 ? "misc" : safe;
    }
}
