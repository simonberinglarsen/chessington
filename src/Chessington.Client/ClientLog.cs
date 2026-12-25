using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Chessington.Client;

/// <summary>
/// Window/fullscreen diagnostic log. Every line is written to window-debug.log next to the
/// client executable (overwritten each launch). File I/O happens on a background thread so
/// logging can never block the render loop.
/// </summary>
internal static class ClientLog
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly BlockingCollection<string> Queue = new(new ConcurrentQueue<string>());
    private static StreamWriter? _writer;
    private static volatile bool _failed;

    public static string FilePath { get; private set; } = "";

    public static double Now => Clock.Elapsed.TotalSeconds;

    public static void Init()
    {
        try
        {
            FilePath = Path.Combine(AppContext.BaseDirectory, "window-debug.log");
            _writer = new StreamWriter(FilePath, append: false, new UTF8Encoding(false)) { AutoFlush = true };

            var thread = new Thread(WriterLoop)
            {
                IsBackground = true,
                Name = "ClientLog",
            };
            thread.Start();

            Write($"=== Chessington client diagnostic log {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} ===");
            Write($"[system] os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} framework={RuntimeInformation.FrameworkDescription} cpus={Environment.ProcessorCount} interactive={Environment.UserInteractive}");
            Write($"[system] baseDir={AppContext.BaseDirectory}");
            Write($"[system] args={string.Join(' ', Environment.GetCommandLineArgs())}");
            Write($"[system] logFile={FilePath}");
        }
        catch (Exception ex)
        {
            _failed = true;
            Console.WriteLine("[log] failed to open log file: " + ex.Message);
        }
    }

    public static void Write(string message)
    {
        if (_failed)
            return;

        string line = $"[{DateTime.Now:HH:mm:ss.fff} +{Now,8:0.000}] {message}";
        try
        {
            Queue.Add(line);
        }
        catch
        {
            // Never let logging break the game.
        }
    }

    private static void WriterLoop()
    {
        try
        {
            foreach (string line in Queue.GetConsumingEnumerable())
            {
                try
                {
                    _writer?.WriteLine(line);
                }
                catch
                {
                    _failed = true;
                }
            }
        }
        catch
        {
            _failed = true;
        }
    }
}
