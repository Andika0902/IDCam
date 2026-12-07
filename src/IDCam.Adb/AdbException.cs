namespace IDCam.Adb;

public enum AdbErrorKind { NotFound, Timeout, CommandFailed, InvalidInput }

public sealed class AdbException : Exception
{
    public AdbException(AdbErrorKind kind, string message, Exception? inner = null) : base(message, inner) => Kind = kind;

    public AdbErrorKind Kind { get; }
}
