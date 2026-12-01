using Cognex.VisionPro;
using System;
using System.Collections.Generic;

namespace VProSTD_MultiCAM
{
    /// <summary>
    /// 카메라 이미지 입력. VisionApp 은 카메라 종류와 상관없이 이것만 쓴다.
    ///   지금 : CognexCameraSource (VisionPro 가 찾는 카메라, GigE)
    ///   나중 : Euresys CameraLink 에어리어 카메라 (Euresys SDK 로 취득 → CogImage8Grey 로 변환)
    /// [안전] 카메라를 연(Open) 순간 카메라에 연결된다. 카메라 자체는 프로그램을 끝내야 해제된다 (VisionApp.ReleaseCameras).
    /// </summary>
    public interface ICameraSource : IDisposable
    {
        string CameraName { get; }   // 화면 표시용 (예: "acA2440-20gm (12345678)")
        string Serial { get; }
        string VideoFormat { get; }
        bool IsConnected { get; }

        /// <summary>노출 시간(ms). 바꿀 수 없는 카메라면 null.</summary>
        double? Exposure { get; set; }

        /// <summary>소프트웨어 트리거로 1장 취득. 실패하면 남은 요청을 지우고(Flush) 예외를 던진다.</summary>
        ICogImage Grab();

        /// <summary>
        /// 취득 요청만 보낸다 (여러 카메라를 거의 같은 때 찍기 위해). 돌려주는 티켓으로 CompleteGrab 을 부른다.
        /// </summary>
        int StartGrab();

        /// <summary>
        /// StartGrab 의 티켓으로 이미지를 받는다. [안전] 반드시 받은 티켓으로 (−1 쓰지 않음: 이전 요청 이미지가 나올 수 있음).
        /// 실패하면 남은 요청을 지우고(Flush) 예외를 던진다.
        /// </summary>
        ICogImage CompleteGrab(int ticket);

        /// <summary>
        /// 남은 취득 요청·이미지를 모두 지운다. 실패·시간 초과·STOP·노출 변경 뒤에 부른다 (0단계 시험 E 에서 남는 것을 확인함).
        /// </summary>
        void Flush();
    }

    /// <summary>
    /// 찾은 카메라 하나 (CONNECT CAMERA 탭 카메라 목록)
    /// </summary>
    public class CameraInfo
    {
        public string Name;
        public string Serial;

        public override string ToString()
        {
            return Name + " (" + Serial + ")";
        }
    }

    /// <summary>
    /// VisionPro 카메라 (CogFrameGrabbers 에 나오는 카메라).
    /// .vpp(CogAcqFifoTool) 를 불러오지 않고, CameraSettings 값으로 코드에서 직접 AcqFifo 를 만든다.
    /// </summary>
    public class CognexCameraSource : ICameraSource
    {
        private ICogFrameGrabber _frameGrabber;
        private ICogAcqFifo _fifo;

        public string VideoFormat { get; private set; }

        private CognexCameraSource(ICogFrameGrabber frameGrabber, ICogAcqFifo fifo, string videoFormat)
        {
            _frameGrabber = frameGrabber;
            _fifo = fifo;
            VideoFormat = videoFormat;
        }

        /// <summary>
        /// 연결된 카메라 목록. [안전] CogFrameGrabbers 를 만들면 카메라를 검색한다 (종료 시 해제 필요).
        /// </summary>
        public static List<CameraInfo> FindCameras()
        {
            List<CameraInfo> cameras = new List<CameraInfo>();
            CogFrameGrabbers frameGrabbers = new CogFrameGrabbers();
            foreach (ICogFrameGrabber frameGrabber in frameGrabbers)
            {
                CameraInfo info = new CameraInfo();
                info.Name = frameGrabber.Name;
                info.Serial = frameGrabber.SerialNumber;
                cameras.Add(info);
            }
            return cameras;
        }

        /// <summary>
        /// 카메라 열기: 시리얼로 찾고(비어 있으면 첫 번째), 영상 형식을 정해 AcqFifo 를 만든다.
        /// </summary>
        /// [1단계 화면용, 5단계에서 지움] 카메라 1대 방식
        public static CognexCameraSource Open(CameraSettings settings)
        {
            CogFrameGrabbers frameGrabbers = new CogFrameGrabbers();
            if (frameGrabbers.Count == 0) throw new InvalidOperationException("연결된 카메라가 없습니다.");

            ICogFrameGrabber frameGrabber = FindBySerial(frameGrabbers, settings.Serial);
            return OpenFifo(frameGrabber, settings.VideoFormat, settings.TimeoutMs, 0);
        }

        /// <summary>
        /// 채널 카메라 열기. frameGrabbers 는 부르는 쪽에서 한 번만 검색해서 넘긴다 (4대 연결에 검색 4번 하지 않게).
        /// 시리얼이 비어 있으면 열지 않는다 (채널 번호가 바뀌지 않도록 첫 번째 카메라로 대신하지 않음).
        /// 0단계 시험: 화면 스레드가 아닌 스레드에서 열어도 된다.
        /// </summary>
        public static CognexCameraSource Open(CogFrameGrabbers frameGrabbers, ChannelSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.Serial)) throw new InvalidOperationException("카메라 시리얼이 정해지지 않았습니다. CONNECT CAMERA 탭에서 카메라를 고르고 SAVE 하세요.");
            if (frameGrabbers.Count == 0) throw new InvalidOperationException("연결된 카메라가 없습니다.");

            ICogFrameGrabber frameGrabber = FindBySerial(frameGrabbers, settings.Serial);
            return OpenFifo(frameGrabber, settings.VideoFormat, settings.TimeoutMs, settings.PacketSize);
        }

        /// <summary>
        /// AcqFifo 만들기: 영상 형식, 흑백, 제한 시간, 소프트웨어 트리거, (0 이 아니면) 패킷 크기
        /// </summary>
        private static CognexCameraSource OpenFifo(ICogFrameGrabber frameGrabber, string wantedVideoFormat, int timeoutMs, int packetSize)
        {
            string videoFormat = ChooseVideoFormat(frameGrabber, wantedVideoFormat);

            ICogAcqFifo fifo = frameGrabber.CreateAcqFifo(videoFormat, CogAcqFifoPixelFormatConstants.Format8Grey, 0, true);
            try
            {
                fifo.Timeout = timeoutMs > 0 ? timeoutMs : 2000;

                // 소프트웨어 트리거: Acquire() / StartAcquire() 를 부를 때 1장 찍는다
                if (fifo.OwnedTriggerParams != null)
                {
                    fifo.OwnedTriggerParams.TriggerModel = CogAcqTriggerModelConstants.Manual;
                    fifo.OwnedTriggerParams.TriggerEnabled = true;
                }

                if (packetSize > 0 && fifo.OwnedGigEVisionTransportParams != null)
                {
                    fifo.OwnedGigEVisionTransportParams.PacketSize = packetSize;
                }
            }
            catch
            {
                VppFile.Release(fifo);
                throw;
            }

            return new CognexCameraSource(frameGrabber, fifo, videoFormat);
        }

        private static ICogFrameGrabber FindBySerial(CogFrameGrabbers frameGrabbers, string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return frameGrabbers[0];

            foreach (ICogFrameGrabber frameGrabber in frameGrabbers)
            {
                if (string.Equals(frameGrabber.SerialNumber, serial.Trim(), StringComparison.OrdinalIgnoreCase)) return frameGrabber;
            }
            throw new InvalidOperationException("시리얼 " + serial + " 카메라를 찾을 수 없습니다. CONNECT CAMERA 탭에서 카메라를 다시 고르고 SAVE 하세요.");
        }

        private static string ChooseVideoFormat(ICogFrameGrabber frameGrabber, string wanted)
        {
            int count = frameGrabber.AvailableVideoFormats.Count;
            if (count == 0) throw new InvalidOperationException("카메라의 영상 형식을 찾을 수 없습니다.");
            if (string.IsNullOrWhiteSpace(wanted)) return frameGrabber.AvailableVideoFormats[0];

            for (int i = 0; i < count; i++)
            {
                if (frameGrabber.AvailableVideoFormats[i] == wanted) return wanted;
            }
            throw new InvalidOperationException("이 카메라에는 영상 형식 '" + wanted + "' 이(가) 없습니다.");
        }

        public string CameraName
        {
            get
            {
                if (_frameGrabber == null) return "카메라 없음";
                return _frameGrabber.Name + " (" + _frameGrabber.SerialNumber + ")";
            }
        }

        public string Serial
        {
            get { return _frameGrabber != null ? _frameGrabber.SerialNumber : ""; }
        }

        public bool IsConnected
        {
            get { return _fifo != null; }
        }

        public double? Exposure
        {
            get
            {
                if (_fifo == null || _fifo.OwnedExposureParams == null) return null;
                return _fifo.OwnedExposureParams.Exposure;
            }
            set
            {
                if (value == null) return;
                if (_fifo == null || _fifo.OwnedExposureParams == null) return;
                _fifo.OwnedExposureParams.Exposure = value.Value;
            }
        }

        public ICogImage Grab()
        {
            if (_fifo == null) throw new InvalidOperationException("카메라가 연결되어 있지 않습니다.");

            try
            {
                int triggerNumber;
                ICogImage image = _fifo.Acquire(out triggerNumber);
                if (image == null) throw new InvalidOperationException("이미지 취득 실패");
                return image;
            }
            catch
            {
                Flush();   // [안전] 완료하지 못한 요청이 다음 취득에 섞이지 않게
                throw;
            }
        }

        public int StartGrab()
        {
            if (_fifo == null) throw new InvalidOperationException("카메라가 연결되어 있지 않습니다.");
            return _fifo.StartAcquire();
        }

        public ICogImage CompleteGrab(int ticket)
        {
            if (_fifo == null) throw new InvalidOperationException("카메라가 연결되어 있지 않습니다.");

            try
            {
                int actualTicket;
                int triggerNumber;
                ICogImage image = _fifo.CompleteAcquire(ticket, out actualTicket, out triggerNumber);
                if (image == null) throw new InvalidOperationException("이미지 취득 실패");
                if (actualTicket != ticket) throw new InvalidOperationException("다른 요청의 이미지를 받았습니다 (티켓 " + ticket + " → " + actualTicket + ")");
                return image;
            }
            catch
            {
                Flush();   // [안전] 완료하지 못한 요청이 다음 취득에 섞이지 않게
                throw;
            }
        }

        public void Flush()
        {
            try
            {
                if (_fifo != null) _fifo.Flush();
            }
            catch
            {
                // Flush 실패는 다음 취득에서 오류로 드러난다
            }
        }

        public void Dispose()
        {
            VppFile.Release(_fifo);
            _fifo = null;
            _frameGrabber = null;
        }
    }
}
