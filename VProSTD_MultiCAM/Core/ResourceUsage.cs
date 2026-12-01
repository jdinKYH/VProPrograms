using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 프로그램이 쓰는 메모리·핸들 수 (장시간 실행에서 늘어나는지 보기 위해 로그에 남긴다).
    ///   메모리 : 프로그램 전용 메모리 (VisionPro 이미지 포함). 회차마다 오르내리지만 계속 늘기만 하면 누수
    ///   .NET   : .NET 이 관리하는 메모리
    ///   GDI    : 그림(Bitmap 등) 개수. Windows 한도 10000 에 가까워지면 화면이 그려지지 않는다
    ///   USER   : 창·컨트롤 개수
    ///
    /// 메모리 정리 (6단계 장시간 시험, 2026-12-01):
    ///   VisionPro 이미지는 .NET 밖의 메모리를 쓰는데 .NET 은 자기 메모리(수십 MB)만 보고 정리를 늦게 한다.
    ///   그래서 정리 전까지 이미지가 수 GB 쌓였다 (30분 시험 최고 5GB). → 정한 값을 넘으면 정리를 시킨다 (CollectIfOver).
    /// </summary>
    public static class ResourceUsage
    {
        [DllImport("user32.dll")]
        private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS_EX
        {
            public uint cb;
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize;
            public UIntPtr WorkingSetSize;
            public UIntPtr QuotaPeakPagedPoolUsage;
            public UIntPtr QuotaPagedPoolUsage;
            public UIntPtr QuotaPeakNonPagedPoolUsage;
            public UIntPtr QuotaNonPagedPoolUsage;
            public UIntPtr PagefileUsage;
            public UIntPtr PeakPagefileUsage;
            public UIntPtr PrivateUsage;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX counters, uint size);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        private const uint GR_GDIOBJECTS = 0;
        private const uint GR_USEROBJECTS = 1;

        private static int _collecting;      // 1 = 정리 중 (겹쳐서 하지 않음)
        private static int _collectCount;    // 프로그램 시작 뒤 정리한 횟수 (로그용)

        /// <summary>프로그램 전용 메모리 (MB). 빠르다 (회차마다 불러도 됨). 실패하면 -1.</summary>
        public static long PrivateMB()
        {
            PROCESS_MEMORY_COUNTERS_EX counters;
            if (!GetProcessMemoryInfo(GetCurrentProcess(), out counters, (uint)Marshal.SizeOf(typeof(PROCESS_MEMORY_COUNTERS_EX)))) return -1;
            return (long)(counters.PrivateUsage.ToUInt64() / (1024 * 1024));
        }

        /// <summary>
        /// 메모리가 limitMb 를 넘으면 작업 스레드에서 .NET 메모리 정리를 한다 (기다리지 않고 바로 돌아옴).
        /// 이미 정리 중이면 건너뛴다. limitMb 가 0 이하이면 하지 않는다. [안전] 예외를 던지지 않는다.
        /// </summary>
        public static void CollectIfOver(int limitMb)
        {
            if (limitMb <= 0) return;
            if (Interlocked.CompareExchange(ref _collecting, 1, 0) != 0) return;

            bool started = false;
            try
            {
                long mb = PrivateMB();
                if (mb < 0 || mb < limitMb) return;

                Task.Run(() =>
                {
                    try
                    {
                        // 이미지 메모리는 마무리(finalizer)에서 풀리므로 기다린 뒤 한 번 더 정리
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        Interlocked.Increment(ref _collectCount);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _collecting, 0);
                    }
                });
                started = true;
            }
            catch
            {
            }
            finally
            {
                if (!started) Interlocked.Exchange(ref _collecting, 0);
            }
        }

        /// <summary>로그 한 줄. [안전] 예외를 던지지 않는다.</summary>
        public static string Text()
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    long privateMb = process.PrivateMemorySize64 / (1024 * 1024);
                    long managedMb = GC.GetTotalMemory(false) / (1024 * 1024);
                    uint gdi = GetGuiResources(process.Handle, GR_GDIOBJECTS);
                    uint user = GetGuiResources(process.Handle, GR_USEROBJECTS);
                    return "메모리 " + privateMb + " MB (.NET " + managedMb + " MB, 정리 " + _collectCount + "회), 핸들 " + process.HandleCount +
                           ", GDI " + gdi + ", USER " + user;
                }
            }
            catch (Exception ex)
            {
                return "메모리 확인 실패: " + ex.Message;
            }
        }
    }
}
