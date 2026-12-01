using Cognex.VisionPro;
using System;
using System.Collections.Generic;

namespace VProSTD_MultiCAM
{
    public static class TriggerModes
    {
        public const string Software = "Software";   // 버튼 / AUTO RUN 이 취득 요청 (지금)
        public const string Hardware = "Hardware";   // 나중: PLC 신호 1개를 4대에 분배, 움직이는 제품
    }

    /// <summary>
    /// 회차 하나에서 채널 하나가 얻은 이미지 (또는 오류)
    /// </summary>
    public class CycleImage
    {
        public int Index;            // 채널 번호 1~4
        public ICogImage Image;      // 실패하면 null
        public string Source = "";   // 파일 이름 또는 "CAMERA"
        public string Error;         // 실패 내용 (성공하면 null)
    }

    /// <summary>
    /// 한 회차의 이미지를 채널별로 받아 오는 방법. 취득 다음 단계(검사, 화면, 기록)는 방법과 상관없이 같다.
    ///   SoftwareCycleTrigger : 지금 (StartGrab 을 모두 보내고 → 티켓으로 차례로 받음)
    ///   HardwareCycleTrigger : 나중 (자리만). 트리거 모델 Auto, PLC 신호 1개로 4대가 찍고,
    ///                          채널별로 도착한 이미지를 trigger number 로 같은 회차끼리 맞춤. 한 대가 빠지면 그 채널만 ERROR.
    /// [안전] 예외를 던지지 않는다. 채널별 실패는 CycleImage.Error 로 돌려준다.
    /// </summary>
    public interface ICycleTrigger
    {
        string Name { get; }

        /// <summary>채널 하나만 따로 1회 취득할 수 있는지 (RUN ONCE). 하드웨어 트리거에서는 나중에 정한다.</summary>
        bool SupportsSingleChannel { get; }

        List<CycleImage> AcquireCycle(IList<CameraChannel> channels, bool fileMode);
    }

    /// <summary>
    /// 소프트웨어 트리거: 4채널에 취득 요청(StartGrab)을 먼저 모두 보내 노출 시점을 거의 같게 하고, 그다음 티켓으로 하나씩 받는다.
    /// Cognex 카메라의 StartGrab 은 카메라에 TriggerSoftware 명령을 보낸다 (CognexCameraSource 설명 참고, 실패 시 Manual).
    /// (완료를 차례로 받아도 촬영은 이미 같이 시작했으므로 걸리는 시간은 가장 느린 카메라 정도)
    /// 정지한 제품용. 명령을 차례로 보내므로 카메라 사이에 수 ms 차이가 있다.
    /// </summary>
    public class SoftwareCycleTrigger : ICycleTrigger
    {
        public string Name
        {
            get { return TriggerModes.Software; }
        }

        public bool SupportsSingleChannel
        {
            get { return true; }
        }

        public List<CycleImage> AcquireCycle(IList<CameraChannel> channels, bool fileMode)
        {
            List<CycleImage> images = new List<CycleImage>();
            foreach (CameraChannel channel in channels)
            {
                CycleImage item = new CycleImage();
                item.Index = channel.Index;
                images.Add(item);
            }

            if (fileMode)
            {
                for (int i = 0; i < channels.Count; i++)
                {
                    try
                    {
                        string source;
                        images[i].Image = channels[i].NextFileImage(out source);
                        images[i].Source = source;
                    }
                    catch (Exception ex)
                    {
                        images[i].Source = "FILE";
                        images[i].Error = ex.Message;
                    }
                }
                return images;
            }

            // 1) 요청을 모두 보낸다
            int[] tickets = new int[channels.Count];
            for (int i = 0; i < channels.Count; i++)
            {
                images[i].Source = "CAMERA";
                try
                {
                    tickets[i] = channels[i].StartGrab();
                }
                catch (Exception ex)
                {
                    images[i].Error = ex.Message;
                }
            }

            // 2) 받은 티켓으로 하나씩 받는다 (실패하면 그 채널은 Flush 됨)
            for (int i = 0; i < channels.Count; i++)
            {
                if (images[i].Error != null) continue;
                try
                {
                    images[i].Image = channels[i].CompleteGrab(tickets[i]);
                }
                catch (Exception ex)
                {
                    images[i].Error = ex.Message;
                }
            }
            return images;
        }
    }
}
