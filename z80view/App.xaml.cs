using Avalonia;
using Avalonia.Controls;
using Avalonia.Diagnostics;
using Avalonia.Markup.Xaml;

using System;
using System.IO;

namespace z80view
{
    internal static class StartupArguments
    {
        public static string SnapshotPath { get; private set; }
        public static string TraceOutputPath { get; private set; }

        public static void Parse(string[] args)
        {
            for (var index = 0; index < args.Length; index++)
            {
                switch (args[index].ToLowerInvariant())
                {
                    case "--snapshot":
                        SnapshotPath = Next(args, ref index, "--snapshot");
                        break;
                    case "--trace-out":
                        TraceOutputPath = Next(args, ref index, "--trace-out");
                        break;
                    default:
                        throw new ArgumentException($"Unknown option '{args[index]}'.");
                }
            }

            if (TraceOutputPath != null && SnapshotPath == null)
                throw new ArgumentException("--trace-out requires --snapshot.");
        }

        private static string Next(string[] args, ref int index, string option)
        {
            if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
                throw new ArgumentException($"{option} requires a path.");
            return Path.GetFullPath(args[index]);
        }
    }

    class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
            base.Initialize();
        }

        static void Main(string[] args)
        {
            try
            {
                StartupArguments.Parse(args);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                Environment.ExitCode = 2;
                return;
            }

            AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .Start<MainWindow>();
        }
    }
}
