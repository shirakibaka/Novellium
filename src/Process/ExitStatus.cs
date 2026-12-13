namespace Novellium;

// novsh and process exit codes. A child may also return its own numeric code.
internal static class ExitStatus
{
    internal const int Success = 0;
    internal const int Failure = 1;
    internal const int Usage = 2;
    internal const int CommandNotFound = 127;
    internal const int Killed = 137;
}
