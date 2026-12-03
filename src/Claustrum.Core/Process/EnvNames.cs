using Claustrum.Core.Platform;

namespace Claustrum.Core.Process;

// How the child's OS compares environment variable names: case-insensitively on Windows, exactly elsewhere.
public static class EnvNames
{
    public static StringComparer Comparer(IPlatform platform) =>
        platform.Os == ClaustrumOs.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
