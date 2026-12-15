// Process.cs — PInfo: process metadata class
using System.Threading;
using Novellium.IO;

namespace Novellium.Process;

public class PInfo
{
    public int Pid;
    internal volatile int ParentPid;
    public string Name = "";
    internal volatile PState State;
    public int ExitCode;
    public int BuiltinStatus;
    public int? RequestedExitCode;
    internal volatile bool KillReq;
    internal bool IsWaited;
    internal bool WaitActive;
    public Thread? Thread;
    public string CurrentDirectory = "/";
    internal DescriptorTable Descriptors = new();
    public string OutputBuffer = "";
}
