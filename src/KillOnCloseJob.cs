using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AIMeter
{
    /// <summary>
    /// A Windows job that ends every process in it when its handle closes: on Dispose, or when AI Meter exits or
    /// crashes and Windows closes the handle itself. A helper program and the children it starts after joining the
    /// job therefore never outlive the reading that started them, even when the launcher exits first. Creating or
    /// joining the job can fail (an old Windows, a parent job that forbids nesting); callers then keep their own
    /// cleanup, so the job is an extra guarantee, never the only one.
    /// </summary>
    internal sealed class KillOnCloseJob : IDisposable
    {
        private const int ExtendedLimitInformation = 9;
        private const uint LimitKillOnJobClose = 0x2000;

        private IntPtr handle;

        public KillOnCloseJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero) return;
            var info = new ExtendedLimits { LimitFlags = LimitKillOnJobClose };
            int size = Marshal.SizeOf(typeof(ExtendedLimits));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                if (!SetInformationJobObject(handle, ExtendedLimitInformation, buffer, (uint)size)) Dispose();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>
        /// Puts a started process in the job; false when there is no job or Windows refused. Children the process
        /// starts from then on join too; one started before this call does not, so call it right after Start.
        /// </summary>
        public bool Add(Process process)
        {
            return handle != IntPtr.Zero && AssignProcessToJobObject(handle, process.Handle);
        }

        /// <summary>Closes the job, which ends every process still in it.</summary>
        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            CloseHandle(handle);
            handle = IntPtr.Zero;
        }

        /// <summary>
        /// JOBOBJECT_EXTENDED_LIMIT_INFORMATION with its nested JOBOBJECT_BASIC_LIMIT_INFORMATION and IO_COUNTERS
        /// written out field by field. Sequential layout pads them exactly as the nested structures would, on both
        /// 32-bit and 64-bit Windows; a class rather than a struct because it is only ever marshalled, never compared.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private sealed class ExtendedLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
