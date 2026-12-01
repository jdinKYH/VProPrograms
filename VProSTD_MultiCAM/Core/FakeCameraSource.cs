using Cognex.VisionPro;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 시험용 카메라: 이미지 파일을 차례로 돌려준다. 카메라 없이 동시 실행·오류·응답 없음을 시험하기 위해 쓴다.
    /// system.xml 채널의 Type = "Fake" 와 Fake 설정(이미지 경로, 지연, 실패, 멈춤)으로 켠다. 실제 장비에서는 쓰지 않는다.
    /// </summary>
    public class FakeCameraSource : ICameraSource
    {
        private readonly int _index;
        private readonly FakeCameraOptions _options;
        private readonly FileImageSource _files = new FileImageSource();
        private readonly object _sync = new object();
        private readonly Dictionary<int, Stopwatch> _pending = new Dictionary<int, Stopwatch>();   // 티켓 → 요청 시각
        private int _nextTicket;
        private int _grabCount;
        private bool _connected = true;
        private double _exposure = 10;

        public FakeCameraSource(int index, FakeCameraOptions options)
        {
            _index = index;
            _options = options ?? new FakeCameraOptions();

            string path = _options.ImagePath ?? "";
            if (Directory.Exists(path)) _files.SetFolder(path);
            else if (File.Exists(path)) _files.SetSingleFile(path);
            else throw new InvalidOperationException("시험 카메라 이미지 경로가 없습니다: " + path);
        }

        public string CameraName
        {
            get { return "Fake Camera " + _index; }
        }

        public string Serial
        {
            get { return "FAKE-" + _index; }
        }

        public string VideoFormat
        {
            get { return "Fake"; }
        }

        public bool IsConnected
        {
            get { return _connected; }
        }

        public string AcquireMode
        {
            get { return "시험 카메라"; }
        }

        public double? Exposure
        {
            get { return _exposure; }
            set { if (value != null) _exposure = value.Value; }
        }

        public ICogImage Grab()
        {
            return CompleteGrab(StartGrab());
        }

        public int StartGrab()
        {
            lock (_sync)
            {
                _nextTicket++;
                _pending[_nextTicket] = Stopwatch.StartNew();
                return _nextTicket;
            }
        }

        public ICogImage CompleteGrab(int ticket)
        {
            Stopwatch requested;
            int count;
            lock (_sync)
            {
                if (!_pending.TryGetValue(ticket, out requested)) throw new InvalidOperationException("없는 요청입니다 (티켓 " + ticket + ")");
                _pending.Remove(ticket);
                _grabCount++;
                count = _grabCount;
            }

            // 촬영·전송 시간 흉내 (요청한 때부터)
            int wait = _options.DelayMs - (int)requested.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep(wait);

            if (_options.HangFrom > 0 && count >= _options.HangFrom)
            {
                // 응답 없음 흉내: 아주 오래 멈춘다 (시험에서 제한 시간을 확인하기 위해)
                Thread.Sleep(TimeSpan.FromMinutes(10));
            }
            if (_options.FailFrom > 0 && count >= _options.FailFrom) throw new TimeoutException("시험 카메라: 취득 시간 초과 (FailFrom)");
            if (_options.FailEvery > 0 && count % _options.FailEvery == 0) throw new TimeoutException("시험 카메라: 취득 시간 초과 (FailEvery)");

            string name;
            lock (_sync)
            {
                return _files.Next(out name);
            }
        }

        public void Flush()
        {
            lock (_sync)
            {
                _pending.Clear();
            }
        }

        public void Dispose()
        {
            _connected = false;
            Flush();
        }
    }
}
