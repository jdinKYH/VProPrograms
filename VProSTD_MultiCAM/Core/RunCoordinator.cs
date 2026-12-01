using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 채널 하나의 검사 결과 (화면 표시·기록용)
    /// </summary>
    public class ChannelRunResult
    {
        public int Index;               // 채널 1~4
        public long Seq;                // 회차 번호 (AUTO 회차 1번 또는 RUN ONCE 1번마다 새 번호)
        public string Mode = "";        // "AUTO" / "ONCE"
        public InspectionResult Result;
    }

    /// <summary>
    /// AUTO RUN 회차 하나의 결과
    /// </summary>
    public class CycleResult
    {
        public long Seq;
        public List<ChannelRunResult> Channels = new List<ChannelRunResult>();
        public double AcquireMs;        // 취득에 걸린 시간
        public double CycleMs;          // 취득 + 검사 + 기록(CSV)
    }

    /// <summary>
    /// 검사 진행 담당: AUTO RUN (4채널이 한 회차씩 같이) / RUN ONCE (채널마다 따로).
    ///
    /// 회차 흐름 (RunAutoAsync, 화면 스레드에서 부른다)
    ///   ① [작업 스레드] 트리거로 채널 이미지 받기 → 채널별 검사 (ParallelInspect 면 동시에) → 로그·CSV
    ///   ② [부른 스레드 = 화면] afterCycle: 화면 표시, 결과 이미지 만들기·저장
    ///   ③ 연속 오류 확인 → 다음 회차
    ///   - 화면 표시가 끝나야 다음 회차를 시작한다 (표시 중인 Record 를 다음 Run 이 바꾸지 않게).
    ///   - 화면 스레드는 기다리지(Wait) 않고 await 만 한다 → 서로 기다려 멈추는 일이 없다.
    ///   - 한 회차가 ChannelResponseTimeoutMs 를 넘으면 "응답 없음" 으로 AUTO 를 멈춘다 (ToolBlock 실행은 밖에서 끊을 수 없으므로 표시·정지만).
    /// </summary>
    public class RunCoordinator
    {
        private readonly MultiVisionApp _app;
        private long _seq;
        private CancellationTokenSource _autoCancel;

        public ICycleTrigger Trigger { get; private set; }

        /// <summary>응답 없음이 난 뒤에는 프로그램을 다시 시작해야 한다 (AUTO / RUN ONCE 막음)</summary>
        public bool IsHung { get; private set; }

        public RunCoordinator(MultiVisionApp app)
        {
            _app = app;
            Trigger = CreateTrigger(app.System.TriggerMode);
        }

        private static ICycleTrigger CreateTrigger(string mode)
        {
            // 나중: if (mode == TriggerModes.Hardware) return new HardwareCycleTrigger(...);
            return new SoftwareCycleTrigger();
        }

        public long NextSeq()
        {
            return Interlocked.Increment(ref _seq);
        }

        /// <summary>
        /// AUTO RUN 대상 채널: 검사 대상(system 사용 + recipe 사용)인 채널
        /// </summary>
        public List<CameraChannel> AutoChannels()
        {
            List<CameraChannel> list = new List<CameraChannel>();
            foreach (CameraChannel channel in _app.Channels)
            {
                if (channel.IsInspected) list.Add(channel);
            }
            return list;
        }

        /// <summary>
        /// AUTO RUN 을 시작할 수 있는지 확인. 문제가 있으면 목록 (비어 있으면 시작 가능)
        /// </summary>
        public List<string> CheckReadyForAuto()
        {
            List<string> problems = new List<string>();
            if (IsHung) problems.Add("응답 없는 채널이 있습니다. 프로그램을 다시 시작하세요.");
            if (_app.RecipeName == null) problems.Add("레시피를 먼저 불러오세요.");

            List<CameraChannel> channels = AutoChannels();
            if (channels.Count == 0) problems.Add("검사할 채널이 없습니다 (SYSTEM 사용 / 레시피 사용 확인).");

            foreach (CameraChannel channel in channels)
            {
                if (channel.Job == null) problems.Add(channel.Label + ": 레시피에 Job 이 없습니다.");
                if (_app.FileMode)
                {
                    if (channel.Files.FileCount == 0) problems.Add(channel.Label + ": 이미지 파일/폴더를 고르지 않았습니다 (File Mode).");
                }
                else if (!channel.IsConnected)
                {
                    problems.Add(channel.Label + ": 카메라가 연결되어 있지 않습니다.");
                }
            }
            return problems;
        }

        #region AUTO RUN

        /// <summary>
        /// AUTO RUN. STOP(StopAuto) 또는 정지 조건까지 회차를 반복한다. 돌려주는 값: 멈춘 이유.
        /// afterCycle: 회차마다 부른 쪽(화면) 스레드에서 실행된다 (화면 표시, 결과 이미지 저장). null 이면 건너뜀.
        /// </summary>
        public async Task<string> RunAutoAsync(Func<CycleResult, Task> afterCycle)
        {
            if (_app.IsAutoRunning) return "이미 AUTO RUN 중입니다.";

            List<string> problems = CheckReadyForAuto();
            if (problems.Count > 0)
            {
                string text = string.Join(" / ", problems.ToArray());
                _app.WriteLog("AUTO: 시작할 수 없음 - " + text, LogKind.Warning);
                return text;
            }

            List<CameraChannel> channels = AutoChannels();
            foreach (CameraChannel channel in channels) channel.ResetConsecutiveErrors();

            _autoCancel = new CancellationTokenSource();
            CancellationToken token = _autoCancel.Token;
            _app.IsAutoRunning = true;
            _app.WriteLog("AUTO: 시작 (" + ChannelNames(channels) + ", " + Trigger.Name + (_app.FileMode ? ", File Mode" : "") +
                          (_app.System.ParallelInspect ? ", 동시 검사" : ", 차례 검사") + ")");
            _app.WriteLog("MEM: AUTO 시작 - " + ResourceUsage.Text());

            string reason = "STOP";
            int cycleCount = 0;
            AutoTimes times = new AutoTimes();
            Stopwatch memoryClock = Stopwatch.StartNew();
            try
            {
                while (!token.IsCancellationRequested)
                {
                    CycleResult cycle = await RunCycleWithTimeoutAsync(channels);
                    if (cycle == null)
                    {
                        reason = HungReason();
                        break;
                    }
                    cycleCount++;
                    times.Add(cycle);

                    if (afterCycle != null)
                    {
                        try
                        {
                            await afterCycle(cycle);
                        }
                        catch (Exception ex)
                        {
                            _app.WriteLog("AUTO: 화면 표시 오류 - " + ex.Message, LogKind.Warning);
                        }
                    }

                    ResourceUsage.CollectIfOver(_app.System.MemoryCollectMB);   // 화면 표시·저장이 끝난 뒤 (지난 회차 이미지가 쓰레기가 된 때)

                    string errorStop = CheckConsecutiveErrors(channels);
                    if (errorStop != null)
                    {
                        reason = errorStop;
                        break;
                    }

                    int memoryMinutes = _app.System.MemoryLogMinutes;
                    if (memoryMinutes > 0 && memoryClock.Elapsed.TotalMinutes >= memoryMinutes)
                    {
                        memoryClock.Restart();
                        _app.WriteLog("MEM: 회차 " + cycleCount + " - " + ResourceUsage.Text());
                        _app.WriteLog("AUTO: " + times.Text());
                    }
                }
            }
            finally
            {
                _app.IsAutoRunning = false;
                _autoCancel = null;
                if (!IsHung) FlushAll(channels);   // [안전] 남은 취득 요청이 다음 실행에 섞이지 않게
            }

            LogKind kind = reason == "STOP" ? LogKind.Info : LogKind.Ng;
            _app.WriteLog("AUTO: 정지 - " + reason, kind);
            if (cycleCount > 0) _app.WriteLog("AUTO: " + times.Text());
            _app.WriteLog("MEM: AUTO 정지 (회차 " + cycleCount + ") - " + ResourceUsage.Text());
            return reason;
        }

        /// <summary>
        /// AUTO 회차 시간 모음 (로그용). 취득 = 4채널 이미지 받기, 검사 = 취득+검사+CSV, 전체 = 화면 표시·저장까지 한 회차 간격.
        /// </summary>
        private class AutoTimes
        {
            private int _count;
            private double _acquireSum;
            private double _acquireMax;
            private double _cycleSum;
            private double _cycleMax;
            private readonly Stopwatch _total = Stopwatch.StartNew();

            public void Add(CycleResult cycle)
            {
                _count++;
                _acquireSum += cycle.AcquireMs;
                _cycleSum += cycle.CycleMs;
                if (cycle.AcquireMs > _acquireMax) _acquireMax = cycle.AcquireMs;
                if (cycle.CycleMs > _cycleMax) _cycleMax = cycle.CycleMs;
            }

            public string Text()
            {
                if (_count == 0) return "회차 0";
                return "회차 " + _count + ", 취득 평균 " + (_acquireSum / _count).ToString("0") + " ms (최대 " + _acquireMax.ToString("0") +
                       "), 검사까지 평균 " + (_cycleSum / _count).ToString("0") + " ms (최대 " + _cycleMax.ToString("0") +
                       "), 화면 포함 1회차 " + (_total.Elapsed.TotalMilliseconds / _count).ToString("0") + " ms";
            }
        }

        /// <summary>
        /// STOP: 진행 중인 회차를 끝낸 뒤 멈춘다 (기다리지 않고 바로 돌아옴).
        /// </summary>
        public void StopAuto()
        {
            CancellationTokenSource cancel = _autoCancel;
            if (cancel != null) cancel.Cancel();
        }

        /// <summary>
        /// 회차 하나를 작업 스레드에서 실행하고, 제한 시간을 넘으면 null (응답 없음).
        /// </summary>
        private async Task<CycleResult> RunCycleWithTimeoutAsync(List<CameraChannel> channels)
        {
            long seq = NextSeq();
            bool fileMode = _app.FileMode;
            Task<CycleResult> work = Task.Run(() => RunCycle(channels, seq, fileMode));

            int timeout = _app.System.ChannelResponseTimeoutMs > 0 ? _app.System.ChannelResponseTimeoutMs : 10000;
            Task finished = await Task.WhenAny(work, Task.Delay(timeout));
            if (finished == work) return await work;

            // 응답 없음: 작업은 뒤에서 계속 돌 수 있다 (끊을 방법이 없음). 표시하고 멈춘다.
            IsHung = true;
            ObserveLater(work);
            return null;
        }

        /// <summary>
        /// [작업 스레드] 회차 하나: 취득 → 검사 → 로그·CSV. 예외를 던지지 않는다.
        /// </summary>
        private CycleResult RunCycle(List<CameraChannel> channels, long seq, bool fileMode)
        {
            CycleResult cycle = new CycleResult();
            cycle.Seq = seq;
            Stopwatch watch = Stopwatch.StartNew();

            List<CycleImage> images;
            try
            {
                images = Trigger.AcquireCycle(channels, fileMode);
            }
            catch (Exception ex)
            {
                // 트리거는 예외를 던지지 않게 만들었지만, 만약을 위해 모든 채널을 오류로
                images = new List<CycleImage>();
                foreach (CameraChannel channel in channels)
                {
                    CycleImage item = new CycleImage();
                    item.Index = channel.Index;
                    item.Error = "취득 오류: " + ex.Message;
                    images.Add(item);
                }
            }
            cycle.AcquireMs = watch.Elapsed.TotalMilliseconds;

            ChannelRunResult[] results = new ChannelRunResult[channels.Count];
            if (_app.System.ParallelInspect && channels.Count > 1)
            {
                Task[] tasks = new Task[channels.Count];
                for (int i = 0; i < channels.Count; i++)
                {
                    int n = i;
                    tasks[n] = Task.Run(() => results[n] = InspectAndRecord(channels[n], images[n], seq, "AUTO"));
                }
                Task.WaitAll(tasks);   // 작업 스레드 안에서 기다림 (화면 스레드 아님)
            }
            else
            {
                for (int i = 0; i < channels.Count; i++) results[i] = InspectAndRecord(channels[i], images[i], seq, "AUTO");
            }

            cycle.Channels.AddRange(results);
            cycle.CycleMs = watch.Elapsed.TotalMilliseconds;
            return cycle;
        }

        private string CheckConsecutiveErrors(List<CameraChannel> channels)
        {
            int limit = _app.System.MaxConsecutiveErrors;
            if (limit <= 0) return null;

            List<string> stopped = new List<string>();
            foreach (CameraChannel channel in channels)
            {
                if (channel.ConsecutiveErrors >= limit) stopped.Add(channel.Label);
            }
            if (stopped.Count == 0) return null;
            return string.Join(", ", stopped.ToArray()) + " 연속 오류 " + limit + "회 (카메라 연결 / 이미지 확인)";
        }

        #endregion

        #region RUN ONCE

        /// <summary>
        /// 채널 하나 1회 검사 (다른 채널의 RUN ONCE 와 동시에 해도 됨). AUTO RUN 중이거나 응답 없음이면 null.
        /// 제한 시간을 넘으면 응답 없음으로 표시하고 null.
        /// </summary>
        public async Task<ChannelRunResult> RunOnceAsync(int index)
        {
            if (_app.IsAutoRunning || IsHung) return null;
            if (!Trigger.SupportsSingleChannel)
            {
                _app.WriteLog(index, "RUN ONCE: 이 트리거 방식에서는 채널별 RUN ONCE 를 할 수 없습니다.", LogKind.Warning);
                return null;
            }

            CameraChannel channel = _app.Channel(index);
            long seq = NextSeq();
            bool fileMode = _app.FileMode;

            Task<ChannelRunResult> work = Task.Run(() =>
            {
                InspectionResult result = channel.AcquireAndInspect(fileMode);
                return Record(channel, result, seq, "ONCE");
            });

            int timeout = _app.System.ChannelResponseTimeoutMs > 0 ? _app.System.ChannelResponseTimeoutMs : 10000;
            Task finished = await Task.WhenAny(work, Task.Delay(timeout));
            if (finished == work)
            {
                ResourceUsage.CollectIfOver(_app.System.MemoryCollectMB);
                return await work;
            }

            IsHung = true;
            ObserveLater(work);
            _app.WriteLog(index, "RUN ONCE: 응답 없음 (" + timeout + " ms 초과). 프로그램을 다시 시작하세요.", LogKind.Ng);
            return null;
        }

        #endregion

        #region 공통

        /// <summary>
        /// [작업 스레드] 회차 이미지로 검사(또는 취득 오류 기록) → 로그·CSV
        /// </summary>
        private ChannelRunResult InspectAndRecord(CameraChannel channel, CycleImage image, long seq, string mode)
        {
            InspectionResult result;
            try
            {
                if (image.Error != null) result = channel.CountImageError(image.Source, image.Error);
                else result = channel.Inspect(image.Image, image.Source);
            }
            catch (Exception ex)
            {
                // CameraChannel 은 예외를 던지지 않지만, 만약을 위해
                result = new InspectionResult();
                result.IsError = true;
                result.Message = ex.Message;
                result.Source = image.Source;
            }
            return Record(channel, result, seq, mode);
        }

        private ChannelRunResult Record(CameraChannel channel, InspectionResult result, long seq, string mode)
        {
            ChannelRunResult run = new ChannelRunResult();
            run.Index = channel.Index;
            run.Seq = seq;
            run.Mode = mode;
            run.Result = result;

            string text = mode + " #" + seq + ": " + result.JudgeText + "  " + result.Source + "  (" + result.TimeMs.ToString("0.0") + " ms)";
            if (result.Message.Length > 0) text += "  " + result.Message;
            _app.WriteLog(channel.Index, text, result.Ok ? LogKind.Ok : LogKind.Ng);

            string csvError = _app.Logger.WriteChannelResult(channel.Index, seq, mode, result);
            if (csvError != null) _app.WriteLog(channel.Index, "결과 기록 실패: " + csvError, LogKind.Warning);
            return run;
        }

        /// <summary>
        /// 이미지 저장 (SYSTEM 탭 설정). resultBitmap 은 화면 스레드에서 만든 것. 실패해도 검사는 계속한다.
        /// 저장은 작업 스레드에서 한다 (화면이 멈추지 않게).
        /// </summary>
        public Task SaveImagesAsync(ChannelRunResult run, Image resultBitmap)
        {
            return Task.Run(() =>
            {
                string error = _app.Logger.SaveChannelImages(run.Index, run.Seq, run.Result, resultBitmap);
                if (error != null) _app.WriteLog(run.Index, "이미지 저장 실패: " + error, LogKind.Warning);
            });
        }

        private void FlushAll(List<CameraChannel> channels)
        {
            if (_app.FileMode) return;
            foreach (CameraChannel channel in channels)
            {
                try { channel.Flush(); } catch { }
            }
        }

        private string HungReason()
        {
            List<string> busy = new List<string>();
            foreach (CameraChannel channel in _app.Channels)
            {
                if (channel.IsBusy) busy.Add(channel.Label);
            }
            string who = busy.Count > 0 ? string.Join(", ", busy.ToArray()) : "채널";
            return who + " 응답 없음 (" + _app.System.ChannelResponseTimeoutMs + " ms 초과). 프로그램을 다시 시작하세요.";
        }

        /// <summary>
        /// 응답 없음으로 버린 작업이 나중에 끝나거나 실패해도 처리되지 않은 예외가 남지 않게
        /// </summary>
        private void ObserveLater(Task work)
        {
            work.ContinueWith(t =>
            {
                if (t.IsFaulted) _app.WriteLog("응답 없던 작업이 오류로 끝남: " + t.Exception.GetBaseException().Message, LogKind.Warning);
                else _app.WriteLog("응답 없던 작업이 늦게 끝남 (결과는 버림)", LogKind.Warning);
            }, TaskScheduler.Default);
        }

        private static string ChannelNames(List<CameraChannel> channels)
        {
            List<string> names = new List<string>();
            foreach (CameraChannel channel in channels) names.Add(channel.Label);
            return string.Join(", ", names.ToArray());
        }

        #endregion
    }
}
