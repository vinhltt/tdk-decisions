using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Terminal;

/// <summary>The few C library calls the terminal needs, for Linux (x64, arm64) and macOS (x64, arm64).</summary>
internal static partial class LibC
{
    private const int Interrupted = 4; // EINTR on both systems

    private const int ReadWrite = 2; // O_RDWR
    private const int NoControllingTerminalLinux = 0x100; // O_NOCTTY
    private const int NoControllingTerminalMac = 0x20000;
    private const int CloseOnExecLinux = 0x80000; // O_CLOEXEC
    private const int CloseOnExecMac = 0x1000000;

    private const int AfterFlush = 2; // TCSAFLUSH: wait for output, then drop unread input

    private const nuint GetWindowSizeLinux = 0x5413; // TIOCGWINSZ
    private const nuint GetWindowSizeMac = 0x40087468;

    /// <summary>Opens a terminal device. The handle is invalid when there is none.</summary>
    public static SafeFileHandle OpenTerminal(string path)
    {
        var flags = OperatingSystem.IsMacOS()
            ? ReadWrite | NoControllingTerminalMac | CloseOnExecMac
            : ReadWrite | NoControllingTerminalLinux | CloseOnExecLinux;
        while (true)
        {
            var descriptor = open(path, flags);
            if (descriptor >= 0 || Marshal.GetLastPInvokeError() != Interrupted)
            {
                return new SafeFileHandle(descriptor, ownsHandle: true);
            }
        }
    }

    /// <summary>Returns the number of bytes read; zero means the end of the input.</summary>
    public static int Read(SafeFileHandle device, Span<byte> buffer)
    {
        while (true)
        {
            var count = read(device, ref MemoryMarshal.GetReference(buffer), (nuint)buffer.Length);
            if (count >= 0)
            {
                return (int)count;
            }

            ThrowUnlessInterrupted();
        }
    }

    public static int Write(SafeFileHandle device, ReadOnlySpan<byte> bytes)
    {
        while (true)
        {
            var count = write(device, ref MemoryMarshal.GetReference(bytes), (nuint)bytes.Length);
            if (count >= 0)
            {
                return (int)count;
            }

            ThrowUnlessInterrupted();
        }
    }

    /// <summary>Returns the bytes for <see cref="TerminalSettings"/>.</summary>
    public static byte[] GetAttributes(SafeFileHandle device)
    {
        var attributes = new byte[TerminalSettings.Size];
        while (tcgetattr(device, ref attributes[0]) != 0)
        {
            ThrowUnlessInterrupted();
        }

        return attributes;
    }

    public static void SetAttributes(SafeFileHandle device, byte[] attributes)
    {
        while (tcsetattr(device, AfterFlush, ref attributes[0]) != 0)
        {
            ThrowUnlessInterrupted();
        }
    }

    /// <summary>Returns the width of the terminal in characters, or zero when it is unknown.</summary>
    public static int GetColumns(SafeFileHandle device)
    {
        var size = default(WindowSize);
        int result;
        if (!OperatingSystem.IsMacOS())
        {
            result = ioctl(device, GetWindowSizeLinux, ref size);
        }
        else if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            result = ioctl(device, GetWindowSizeMac, 0, 0, 0, 0, 0, 0, ref size);
        }
        else
        {
            result = ioctl(device, GetWindowSizeMac, ref size);
        }

        return result == 0 ? size.Columns : 0;
    }

    private static void ThrowUnlessInterrupted()
    {
        var error = Marshal.GetLastPInvokeError();
        if (error != Interrupted)
        {
            throw new IOException($"The terminal failed: {Marshal.GetPInvokeErrorMessage(error)}", new Win32Exception(error));
        }
    }

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint read(SafeFileHandle device, ref byte buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint write(SafeFileHandle device, ref byte buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int tcgetattr(SafeFileHandle device, ref byte attributes);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int tcsetattr(SafeFileHandle device, int when, ref byte attributes);

    // ioctl is variadic in C. On these systems, a pointer behind the fixed parameters is passed like any other parameter, except
    // on macOS arm64.
    [LibraryImport("libc", SetLastError = true)]
    private static partial int ioctl(SafeFileHandle device, nuint request, ref WindowSize size);

    // On macOS arm64, what is variadic goes on the stack. The first eight parameters go into registers, so six unused ones behind
    // the two fixed ones move the pointer to where the function looks for it. Without them it would write to a random address or
    // fail, and the failure would look like a terminal that does not know its width.
    [LibraryImport("libc", SetLastError = true)]
    private static partial int ioctl(
        SafeFileHandle device, nuint request, nint unused3, nint unused4, nint unused5, nint unused6, nint unused7, nint unused8,
        ref WindowSize size);

    /// <summary>A <c>struct winsize</c>, which is the same on both systems.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowSize
    {
        public ushort Rows;
        public ushort Columns;
        public ushort PixelWidth;
        public ushort PixelHeight;
    }
}
