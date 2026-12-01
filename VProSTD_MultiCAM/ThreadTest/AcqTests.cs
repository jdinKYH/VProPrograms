using Cognex.VisionPro;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ThreadTest
{
    /// <summary>
    /// 취득 1회 기록 (시각은 시험 시작부터 잰 ms)
    /// </summary>
    public class AcqSample
    {
        public double StartMs;
        public double EndMs;
        public int ThreadId;
        public bool Ok;
        public string Error = "";

        public double DurationMs
        {
            get { return EndMs - StartMs; }
        }
    }

    /// <summary>
    /// 전용 스레드 시험 결과
    /// </summary>
    public class DedicatedResult
    {
        public List<AcqSample> Samples = new List<AcqSample>();
        public string Error;          // 열기 실패 등 (null 이면 정상)
        public double OpenMs;         // 카메라 검색 + 열기에 걸린 시간
    }

    /// <summary>
    /// 카메라 취득 시험 코드 (화면 코드 없음).
    /// 카메라 여는 방법은 VProSTD CognexCameraSource.Open 과 같다 (첫 번째 영상 형식, 흑백, 소프트웨어 트리거).
    /// </summary>
    public static class AcqTests
    {
        public const int TimeoutMs = 2000;

        // 마지막으로 취득한 이미지 (시험 F 에서 씀)
        private static ICogImage _lastImage;
        public static ICogImage LastImage
        {
            get { return Volatile.Read(ref _lastImage); }
        }

        /// <summary>
        /// 시리얼로 카메라를 찾는다 (VProSTD 와 달리 시리얼이 비어 있으면 첫 번째 카메라).
        /// </summary>
        public static ICogFrameGrabber FindBySerial(CogFrameGrabbers frameGrabbers, string serial)
        {
            if (frameGrabbers.Count == 0) throw new InvalidOperationException("연결된 카메라가 없습니다.");
            if (string.IsNullOrWhiteSpace(serial)) return frameGrabbers[0];

            foreach (ICogFrameGrabber frameGrabber in frameGrabbers)
            {
                if (string.Equals(frameGrabber.SerialNumber, serial.Trim(), StringComparison.OrdinalIgnoreCase)) return frameGrabber;
            }
            throw new InvalidOperationException("고른 카메라를 찾을 수 없습니다.");
        }

        /// <summary>
        /// AcqFifo 만들기 (VProSTD CognexCameraSource.Open 과 같은 설정)
        /// </summary>
        public static ICogAcqFifo OpenFifo(ICogFrameGrabber frameGrabber)
        {
            if (frameGrabber.AvailableVideoFormats.Count == 0) throw new InvalidOperationException("카메라의 영상 형식을 찾을 수 없습니다.");
            string videoFormat = frameGrabber.AvailableVideoFormats[0];

            ICogAcqFifo fifo = frameGrabber.CreateAcqFifo(videoFormat, CogAcqFifoPixelFormatConstants.Format8Grey, 0, true);
            try
            {
                fifo.Timeout = TimeoutMs;
                if (fifo.OwnedTriggerParams != null)
                {
                    fifo.OwnedTriggerParams.TriggerModel = CogAcqTriggerModelConstants.Manual;
                    fifo.OwnedTriggerParams.TriggerEnabled = true;
                }
            }
            catch
            {
                Release(fifo);
                throw;
            }
            return fifo;
        }

        public static void Release(object obj)
        {
            try
            {
                IDisposable disposable = obj as IDisposable;
                if (disposable != null) disposable.Dispose();
            }
            catch
            {
                // [안전] 정리 중 오류는 무시
            }
        }

        /// <summary>
        /// 객체가 COM 객체인지, 실제 형식 이름 (스레드 문제가 생길 수 있는지 판단용)
        /// </summary>
        public static string Describe(string label, object obj)
        {
            if (obj == null) return label + ": null";
            bool isCom = Marshal.IsComObject(obj);
            return label + ": 형식=" + obj.GetType().FullName + ", COM 객체=" + (isCom ? "예" : "아니오");
        }

        public static string ThreadText()
        {
            Thread thread = Thread.CurrentThread;
            return "스레드 " + thread.ManagedThreadId + " (" + thread.GetApartmentState() + ")";
        }

        /// <summary>
        /// 취득을 반복한다. durationMs 동안, 또는 maxCount 장까지. 오류가 나도 계속한다.
        /// </summary>
        public static List<AcqSample> AcquireLoop(ICogAcqFifo fifo, Stopwatch clock, double durationMs, int maxCount)
        {
            List<AcqSample> samples = new List<AcqSample>();
            double untilMs = clock.Elapsed.TotalMilliseconds + durationMs;

            while (clock.Elapsed.TotalMilliseconds < untilMs && samples.Count < maxCount)
            {
                AcqSample sample = new AcqSample();
                sample.ThreadId = Thread.CurrentThread.ManagedThreadId;
                sample.StartMs = clock.Elapsed.TotalMilliseconds;
                try
                {
                    int triggerNumber;
                    ICogImage image = fifo.Acquire(out triggerNumber);
                    sample.Ok = image != null;
                    if (image != null) Volatile.Write(ref _lastImage, image);
                    else sample.Error = "이미지 없음";
                }
                catch (Exception ex)
                {
                    sample.Error = ex.Message;
                }
                sample.EndMs = clock.Elapsed.TotalMilliseconds;
                samples.Add(sample);
            }
            return samples;
        }

        /// <summary>
        /// 화면 스레드를 정말로 막는다 (메시지 처리 없이 바쁘게 기다림. Thread.Sleep 은 일부 COM 호출을 처리할 수 있어 쓰지 않음)
        /// </summary>
        public static void BusyBlock(int ms)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < ms)
            {
                // 일부러 아무것도 하지 않음
            }
        }

        /// <summary>
        /// 취득 통계 한 줄
        /// </summary>
        public static string Stats(List<AcqSample> samples)
        {
            int ok = 0;
            int error = 0;
            double sum = 0;
            double max = 0;
            string firstError = "";
            List<int> threads = new List<int>();

            foreach (AcqSample sample in samples)
            {
                if (sample.Ok)
                {
                    ok++;
                    sum += sample.DurationMs;
                    if (sample.DurationMs > max) max = sample.DurationMs;
                }
                else
                {
                    error++;
                    if (firstError.Length == 0) firstError = sample.Error;
                }
                if (!threads.Contains(sample.ThreadId)) threads.Add(sample.ThreadId);
            }

            string text = "취득 " + samples.Count + "회 (성공 " + ok + ", 실패 " + error + ")";
            if (ok > 0) text += ", 평균 " + (sum / ok).ToString("0.0") + " ms, 최대 " + max.ToString("0.0") + " ms";
            text += ", 스레드 " + string.Join("/", threads.ConvertAll(t => t.ToString()).ToArray());
            if (firstError.Length > 0) text += ", 첫 오류: " + firstError;
            return text;
        }

        /// <summary>
        /// 화면 스레드를 막은 동안(blockStart~blockEnd) 취득이 계속됐는지 판정한다.
        /// </summary>
        public static string JudgeBlock(List<AcqSample> samples, double blockStartMs, double blockEndMs)
        {
            const double margin = 200;   // 막기 시작/끝 바로 근처는 빼고 본다
            int completedInside = 0;
            bool spanned = false;

            foreach (AcqSample sample in samples)
            {
                if (sample.Ok && sample.EndMs > blockStartMs + margin && sample.EndMs < blockEndMs - margin) completedInside++;
                if (sample.StartMs < blockStartMs + margin && sample.EndMs > blockEndMs - margin) spanned = true;
            }

            string detail = "화면 스레드 막은 구간 " + blockStartMs.ToString("0") + "~" + blockEndMs.ToString("0") +
                            " ms, 그 안에 끝난 취득 " + completedInside + "회";

            if (completedInside >= 2) return "판정: 무관 - 화면 스레드를 막아도 취득이 계속됨 (" + detail + ")";
            if (spanned) return "판정: 의존 - 화면 스레드가 풀릴 때까지 취득이 멈춤 (" + detail + ")";
            return "판정: 판단 불가 - 취득이 너무 느리거나 실패함 (" + detail + ")";
        }

        /// <summary>
        /// 전용 스레드 시험: 새 스레드(apartment 지정)에서 카메라 검색 → 열기 → 시험 취득 1회 → durationMs 동안 취득 → 해제.
        /// started 는 취득 반복을 시작할 때 완료된다 (화면이 그때부터 막기를 시작하기 위해).
        /// </summary>
        public static Task<DedicatedResult> RunOnDedicatedThread(ApartmentState apartment, string serial, Stopwatch clock,
                                                                 double durationMs, TaskCompletionSource<bool> started)
        {
            TaskCompletionSource<DedicatedResult> done = new TaskCompletionSource<DedicatedResult>();

            Thread thread = new Thread(() =>
            {
                DedicatedResult result = new DedicatedResult();
                ICogAcqFifo fifo = null;
                try
                {
                    TestLog.Write("  전용 스레드 시작: " + ThreadText());
                    Stopwatch openWatch = Stopwatch.StartNew();
                    CogFrameGrabbers frameGrabbers = new CogFrameGrabbers();
                    ICogFrameGrabber frameGrabber = FindBySerial(frameGrabbers, serial);
                    fifo = OpenFifo(frameGrabber);
                    result.OpenMs = openWatch.Elapsed.TotalMilliseconds;
                    TestLog.Write("  " + Describe("FrameGrabber", frameGrabber));
                    TestLog.Write("  " + Describe("AcqFifo", fifo));
                    TestLog.Write("  열기 " + result.OpenMs.ToString("0") + " ms");

                    // 연결 직후 첫 취득은 느릴 수 있어 결과에서 뺀다
                    List<AcqSample> warmUp = AcquireLoop(fifo, clock, 100000, 1);
                    TestLog.Write("  시험 취득 1회: " + Stats(warmUp));

                    started.TrySetResult(true);
                    result.Samples = AcquireLoop(fifo, clock, durationMs, 10000);
                }
                catch (Exception ex)
                {
                    result.Error = ex.Message;
                    started.TrySetResult(false);
                }
                finally
                {
                    // [안전] 만든 스레드에서 해제
                    Release(fifo);
                }
                done.TrySetResult(result);
            });
            thread.SetApartmentState(apartment);
            thread.IsBackground = true;
            thread.Name = "ThreadTest-" + apartment;
            thread.Start();

            return done.Task;
        }

        /// <summary>
        /// 시험 E: StartAcquire 티켓 / CompleteAcquire / Flush 동작 확인. 부르는 스레드에서 실행한다.
        /// </summary>
        public static void TicketTest(ICogAcqFifo fifo)
        {
            TestLog.Write("  " + ThreadText());

            fifo.Flush();
            TestLog.Write("  Flush 후 상태: " + FifoState(fifo));

            // 1) 티켓 2개를 요청하고, 두 번째 티켓만 완료
            int ticket1 = fifo.StartAcquire();
            int ticket2 = fifo.StartAcquire();
            TestLog.Write("  StartAcquire 2회: 티켓 " + ticket1 + ", " + ticket2 + " / 상태: " + FifoState(fifo));

            int actualTicket;
            int triggerNumber;
            Stopwatch watch = Stopwatch.StartNew();
            ICogImage image = fifo.CompleteAcquire(ticket2, out actualTicket, out triggerNumber);
            TestLog.Write("  CompleteAcquire(티켓 " + ticket2 + "): 받은 티켓 " + actualTicket + ", 트리거 번호 " + triggerNumber +
                          ", 이미지 " + (image != null ? "있음" : "없음") + ", " + watch.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
            TestLog.Write("  두 번째만 완료한 뒤 상태 (첫 번째가 남아 있는지): " + FifoState(fifo));

            // 2) Flush 로 남은 요청이 지워지는지
            fifo.Flush();
            TestLog.Write("  Flush 후 상태 (모두 0 이어야 함): " + FifoState(fifo));

            // 3) 티켓 방식 반복 시간
            double sum = 0;
            double max = 0;
            int count = 10;
            int ok = 0;
            for (int i = 0; i < count; i++)
            {
                watch.Restart();
                try
                {
                    int ticket = fifo.StartAcquire();
                    ICogImage one = fifo.CompleteAcquire(ticket, out actualTicket, out triggerNumber);
                    if (one != null && actualTicket == ticket) ok++;
                }
                catch (Exception ex)
                {
                    TestLog.Write("  티켓 취득 오류: " + ex.Message);
                }
                double ms = watch.Elapsed.TotalMilliseconds;
                sum += ms;
                if (ms > max) max = ms;
            }
            TestLog.Write("  티켓 방식 " + count + "회: 성공(티켓 일치) " + ok + ", 평균 " + (sum / count).ToString("0.0") + " ms, 최대 " + max.ToString("0.0") + " ms");
        }

        /// <summary>
        /// 시험 G: 취득 1장이 오래 걸리는 원인 찾기. 카메라 설정을 기록하고, 설정을 하나씩 바꿔 시간을 잰 뒤 원래대로 되돌린다.
        ///   G1 현재 설정 기록 (노출, 패킷 크기, 지연 단계, 카메라 GenICam 값)
        ///   G2 그대로 5회 (기준)
        ///   G3 노출을 가장 짧게 (0 = 최소)
        ///   G4 지연 단계 0 (가장 빠름, CPU 더 씀)
        ///   G5 패킷 크기를 최대로 (지금보다 클 때만)
        ///   G6 트리거 FreeRun (매번 트리거하는 비용이 있는지)
        /// [안전] 바꾼 값은 finally 에서 되돌린다. 카메라 자체 저장(UserSet)은 하지 않는다.
        /// </summary>
        public static void CameraSettingsTest(ICogAcqFifo fifo)
        {
            TestLog.Write("  " + ThreadText());

            // G1 현재 설정
            ICogAcqExposure exposure = fifo.OwnedExposureParams;
            ICogAcqGigEVisionTransport transport = fifo.OwnedGigEVisionTransportParams;
            ICogAcqTrigger trigger = fifo.OwnedTriggerParams;

            TestLog.Write("  G1 노출: " + (exposure != null ? exposure.Exposure + " ms (최소 " + exposure.MinExposure + " ms)" : "바꿀 수 없음"));
            if (transport != null)
            {
                TestLog.Write("  G1 패킷 크기 " + transport.PacketSize + " (최대 " + transport.PacketSizeMax + "), 지연 단계 " + transport.LatencyLevel +
                              ", 전송 제한 시간 " + transport.TransportTimeout);
            }
            else
            {
                TestLog.Write("  G1 GigE 전송 설정 없음");
            }
            TestLog.Write("  G1 트리거: " + (trigger != null ? trigger.TriggerModel + ", 사용 " + trigger.TriggerEnabled : "없음"));
            WriteCameraFeatures(fifo.FrameGrabber);

            // G2 기준
            TestLog.Write("  G2 그대로: " + TimeAcquire(fifo, 5));

            // G3 노출 최소
            if (exposure != null)
            {
                double original = exposure.Exposure;
                try
                {
                    exposure.Exposure = 0;
                    fifo.Flush();
                    TestLog.Write("  G3 노출 최소(" + exposure.Exposure + " ms): " + TimeAcquire(fifo, 5));
                }
                catch (Exception ex)
                {
                    TestLog.Write("  G3 실패: " + ex.Message);
                }
                finally
                {
                    RestoreQuietly(() => exposure.Exposure = original, "노출");
                }
            }

            if (transport != null)
            {
                // G4 지연 단계 0
                int originalLatency = transport.LatencyLevel;
                try
                {
                    transport.LatencyLevel = 0;
                    fifo.Flush();
                    TestLog.Write("  G4 지연 단계 0: " + TimeAcquire(fifo, 5));
                }
                catch (Exception ex)
                {
                    TestLog.Write("  G4 실패: " + ex.Message);
                }
                finally
                {
                    RestoreQuietly(() => transport.LatencyLevel = originalLatency, "지연 단계");
                }

                // G5 패킷 크기 최대
                int originalPacket = transport.PacketSize;
                int maxPacket = transport.PacketSizeMax;
                if (maxPacket > originalPacket)
                {
                    try
                    {
                        transport.PacketSize = maxPacket;
                        fifo.Flush();
                        TestLog.Write("  G5 패킷 크기 " + transport.PacketSize + ": " + TimeAcquire(fifo, 5));
                    }
                    catch (Exception ex)
                    {
                        TestLog.Write("  G5 실패: " + ex.Message);
                    }
                    finally
                    {
                        RestoreQuietly(() => transport.PacketSize = originalPacket, "패킷 크기");
                    }
                }
                else
                {
                    TestLog.Write("  G5 건너뜀: 패킷 크기가 이미 최대");
                }
            }

            // G6 FreeRun: 카메라가 계속 찍고 Acquire 는 다음 장을 받는다
            if (trigger != null)
            {
                CogAcqTriggerModelConstants originalModel = trigger.TriggerModel;
                try
                {
                    trigger.TriggerModel = CogAcqTriggerModelConstants.FreeRun;
                    fifo.Flush();
                    TestLog.Write("  G6 FreeRun: " + TimeAcquire(fifo, 5));
                }
                catch (Exception ex)
                {
                    TestLog.Write("  G6 실패: " + ex.Message);
                }
                finally
                {
                    RestoreQuietly(() => trigger.TriggerModel = originalModel, "트리거");
                    RestoreQuietly(() => fifo.Flush(), "Flush");
                }
            }

            TestLog.Write("  되돌린 뒤: " + TimeAcquire(fifo, 3));
        }

        /// <summary>
        /// 시험 H: 트리거 방식 비교. 시험 G 에서 Manual(소프트웨어) 트리거 + 카메라 TriggerMode=Off 로 1장 약 400ms.
        ///   H1 FreeRun   : 카메라가 계속 찍고 CompleteAcquire(-1) 로 받음 → 1장 간격이 프레임 속도(약 25ms)면 전송·카메라는 정상
        ///   H2 Auto + 카메라 TriggerMode=On, TriggerSource=Software → TriggerSoftware 명령 → CompleteAcquire(-1)
        ///      (카메라를 트리거 대기로 켜 두고 명령만 보냄. 나중에 PLC 트리거는 TriggerSource 만 Line 으로 바꾸면 같은 구조)
        /// [안전] 끝나면 VisionPro 트리거 모델과 카메라 TriggerMode / TriggerSource 를 원래 값으로 되돌리고 Flush 한다.
        /// </summary>
        public static void TriggerModeTest(ICogAcqFifo fifo)
        {
            TestLog.Write("  " + ThreadText());
            ICogAcqTrigger trigger = fifo.OwnedTriggerParams;
            if (trigger == null)
            {
                TestLog.Write("  트리거 설정이 없는 카메라입니다.");
                return;
            }

            ICogGigEAccess access = null;
            try { access = fifo.FrameGrabber.OwnedGigEAccess; } catch { }

            CogAcqTriggerModelConstants originalModel = trigger.TriggerModel;
            string originalMode = ReadFeature(access, "TriggerMode");
            string originalSource = ReadFeature(access, "TriggerSource");
            TestLog.Write("  처음: VisionPro " + originalModel + ", 카메라 TriggerMode=" + originalMode + ", TriggerSource=" + originalSource);

            // ----- H1 FreeRun -----
            try
            {
                trigger.TriggerModel = CogAcqTriggerModelConstants.FreeRun;
                fifo.Flush();
                TestLog.Write("  H1 FreeRun: 카메라 TriggerMode=" + ReadFeature(access, "TriggerMode"));
                TestLog.Write("  H1 FreeRun (CompleteAcquire -1, 10장): " + TimeComplete(fifo, null, 10));
            }
            catch (Exception ex)
            {
                TestLog.Write("  H1 실패: " + ex.Message);
            }
            finally
            {
                RestoreQuietly(() => trigger.TriggerModel = originalModel, "트리거 모델");
                RestoreQuietly(() => fifo.Flush(), "Flush");
            }

            // ----- H2 Auto + 카메라 소프트웨어 트리거 -----
            if (access == null)
            {
                TestLog.Write("  H2 건너뜀: 카메라 GigEAccess 없음");
            }
            else
            {
                try
                {
                    trigger.TriggerModel = CogAcqTriggerModelConstants.Auto;
                    TestLog.Write("  H2 Auto 로 바꾼 뒤 카메라: TriggerMode=" + ReadFeature(access, "TriggerMode") + ", TriggerSource=" + ReadFeature(access, "TriggerSource"));
                    WriteFeature(access, "TriggerMode", "On");
                    WriteFeature(access, "TriggerSource", "Software");
                    fifo.Flush();
                    TestLog.Write("  H2 설정 뒤 카메라: TriggerMode=" + ReadFeature(access, "TriggerMode") + ", TriggerSource=" + ReadFeature(access, "TriggerSource"));
                    TestLog.Write("  H2 TriggerSoftware → CompleteAcquire (10장): " + TimeComplete(fifo, access, 10));
                }
                catch (Exception ex)
                {
                    TestLog.Write("  H2 실패: " + ex.Message);
                }
                finally
                {
                    RestoreQuietly(() => trigger.TriggerModel = originalModel, "트리거 모델");
                    if (originalSource != null) RestoreQuietly(() => access.SetFeature("TriggerSource", originalSource), "카메라 TriggerSource");
                    if (originalMode != null) RestoreQuietly(() => access.SetFeature("TriggerMode", originalMode), "카메라 TriggerMode");
                    RestoreQuietly(() => fifo.Flush(), "Flush");
                }
            }

            TestLog.Write("  되돌린 뒤: VisionPro " + trigger.TriggerModel + ", 카메라 TriggerMode=" + ReadFeature(access, "TriggerMode") +
                          ", TriggerSource=" + ReadFeature(access, "TriggerSource"));
            TestLog.Write("  되돌린 뒤 Acquire: " + TimeAcquire(fifo, 3));
        }

        /// <summary>
        /// CompleteAcquire(-1) 로 count 장 받는 시간. access 가 있으면 매번 TriggerSoftware 명령을 먼저 보낸다. 첫 1장은 버림.
        /// </summary>
        private static string TimeComplete(ICogAcqFifo fifo, ICogGigEAccess access, int count)
        {
            List<AcqSample> samples = new List<AcqSample>();
            Stopwatch clock = Stopwatch.StartNew();
            for (int i = 0; i <= count; i++)
            {
                AcqSample sample = new AcqSample();
                sample.ThreadId = Thread.CurrentThread.ManagedThreadId;
                sample.StartMs = clock.Elapsed.TotalMilliseconds;
                try
                {
                    if (access != null) access.ExecuteCommand("TriggerSoftware");
                    int ticket;
                    int triggerNumber;
                    ICogImage image = fifo.CompleteAcquire(-1, out ticket, out triggerNumber);
                    sample.Ok = image != null;
                    if (image == null) sample.Error = "이미지 없음";
                }
                catch (Exception ex)
                {
                    sample.Error = ex.Message;
                }
                sample.EndMs = clock.Elapsed.TotalMilliseconds;
                if (i > 0) samples.Add(sample);   // 첫 장은 버림
            }
            return Stats(samples);
        }

        private static string ReadFeature(ICogGigEAccess access, string name)
        {
            if (access == null) return null;
            try
            {
                return access.GetFeature(name);
            }
            catch
            {
                return null;
            }
        }

        private static void WriteFeature(ICogGigEAccess access, string name, string value)
        {
            try
            {
                access.SetFeature(name, value);
            }
            catch (Exception ex)
            {
                TestLog.Write("  카메라 " + name + "=" + value + " 설정 실패: " + ex.Message);
            }
        }

        /// <summary>
        /// 취득 count 회 (첫 1회는 설정 바뀐 뒤라 버림) 시간
        /// </summary>
        private static string TimeAcquire(ICogAcqFifo fifo, int count)
        {
            AcquireLoop(fifo, Stopwatch.StartNew(), 100000, 1);
            return Stats(AcquireLoop(fifo, Stopwatch.StartNew(), 100000, count));
        }

        private static void RestoreQuietly(Action restore, string name)
        {
            try
            {
                restore();
            }
            catch (Exception ex)
            {
                TestLog.Write("  [주의] " + name + " 되돌리기 실패: " + ex.Message);
            }
        }

        /// <summary>
        /// 카메라 GenICam 값 몇 가지 (읽을 수 있는 것만). 카메라마다 이름이 달라 없으면 건너뛴다.
        /// </summary>
        private static void WriteCameraFeatures(ICogFrameGrabber frameGrabber)
        {
            ICogGigEAccess access = null;
            try
            {
                access = frameGrabber.OwnedGigEAccess;
            }
            catch (Exception ex)
            {
                TestLog.Write("  G1 GigEAccess 없음: " + ex.Message);
            }
            if (access == null) return;

            string[] names =
            {
                "ExposureTime", "ExposureTimeAbs", "ExposureAuto",
                "AcquisitionFrameRate", "AcquisitionFrameRateAbs", "AcquisitionFrameRateEnable", "ResultingFrameRate",
                "TriggerMode", "TriggerSource", "TriggerDelay",
                "GevSCPSPacketSize", "GevSCPD", "DeviceLinkThroughputLimit", "DeviceLinkThroughputLimitMode",
                "PixelFormat", "Width", "Height"
            };
            List<string> values = new List<string>();
            foreach (string name in names)
            {
                try
                {
                    if (!access.IsReadable(name)) continue;
                    values.Add(name + "=" + access.GetFeature(name));
                }
                catch
                {
                    // 없는 값은 건너뜀
                }
            }
            TestLog.Write("  G1 카메라 값: " + (values.Count > 0 ? string.Join(", ", values.ToArray()) : "읽은 값 없음"));
        }

        private static string FifoState(ICogAcqFifo fifo)
        {
            try
            {
                int pending;
                int ready;
                bool busy;
                fifo.GetFifoState(out pending, out ready, out busy);
                return "대기 " + pending + ", 준비 " + ready + ", 사용 중 " + busy;
            }
            catch (Exception ex)
            {
                return "상태 읽기 실패 - " + ex.Message;
            }
        }

        /// <summary>
        /// 카메라(프레임 그래버) 연결 해제 - 프로그램 종료 시에만. VProSTD VisionApp.ReleaseCameras 와 같다.
        /// [안전] 지우지 말 것: 카메라 연결을 끊지 않고 종료하면 R6025 오류창이 뜨고 멈춘다.
        /// </summary>
        public static void ReleaseCameras()
        {
            int released = 0;
            List<string> errors = new List<string>();
            try
            {
                CogFrameGrabbers frameGrabbers = new CogFrameGrabbers();
                foreach (ICogFrameGrabber frameGrabber in frameGrabbers)
                {
                    try
                    {
                        frameGrabber.Disconnect(false);
                        released++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(frameGrabber.Name + " - " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }

            if (errors.Count == 0) TestLog.Write("CAMERA: 해제 완료 (" + released + " 대)");
            else TestLog.Write("CAMERA: 해제 " + released + " 대, 실패 - " + string.Join(" / ", errors.ToArray()));
        }
    }
}
