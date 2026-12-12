using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HardwareDeck
{
    internal interface IGpuProcess : IDisposable
    {
        int Id { get; }
        int? ExitCode { get; }
        Task<string> NextLine();
    }

    internal sealed class GpuProcess : IGpuProcess
    {
        readonly Process process = new Process();
        readonly ProcessJob job;
        readonly GpuLineReader output;
        int disposed;
        public int Id { get { return process.Id; } }
        public int? ExitCode
        {
            get
            {
                try { return process.WaitForExit(100) ? (int?)process.ExitCode : null; }
                catch { return null; }
            }
        }

        internal GpuProcess() : this(typeof(Program).Assembly.Location, "--gpu-worker") { }

        // Alternate executables are only used by the compiled integration tests.
        internal GpuProcess(string executable, string arguments)
        {
            try
            {
                job = new ProcessJob("Cannot own the GPU worker lifetime");
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = executable, Arguments = arguments,
                    WorkingDirectory = Path.GetDirectoryName(executable),
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                };
                process.Start();
                job.Assign(process.Handle, "Cannot track the GPU worker");
                output = new GpuLineReader(process.StandardOutput.BaseStream, GpuWorker.MaximumLine);
                // No NVML access until ownership is established. EOF/timeout handles a
                // parent that exits in the short interval before job assignment.
                process.StandardInput.WriteLine(GpuWorker.Handshake);
                process.StandardInput.Flush();
            }
            catch
            {
                try { process.Kill(); } catch { }
                Dispose();
                throw;
            }
        }

        public Task<string> NextLine()
        {
            return output.ReadLine();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            if (job != null)
                job.Dispose();
            try { process.WaitForExit(1000); } catch { }
            process.Dispose();
        }
    }
}
