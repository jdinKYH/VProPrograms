using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ThreadTest
{
    /// <summary>
    /// 시험 기록: 실행 파일 옆 ThreadTest_result_yyyyMMdd_HHmmss.txt 에 한 줄씩 쓰고, 화면에도 보낸다.
    /// 어느 스레드에서 불러도 된다 (파일은 lock, 화면은 Shown 이벤트를 받는 쪽이 BeginInvoke 로 처리).
    /// 카메라 시리얼은 기록하지 않는다 (모델 이름만).
    /// </summary>
    public static class TestLog
    {
        private static readonly object FileLock = new object();

        public static readonly string FilePath = Path.Combine(Application.StartupPath,
            "ThreadTest_result_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");

        /// <summary>한 줄이 추가될 때 (화면 표시용). 부르는 스레드에서 그대로 불린다.</summary>
        public static event Action<string> LineAdded;

        public static void Write(string text)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text;
            try
            {
                lock (FileLock)
                {
                    File.AppendAllText(FilePath, line + "\r\n", Encoding.UTF8);
                }
            }
            catch
            {
                // 기록 실패는 시험을 막지 않는다
            }

            Action<string> handler = LineAdded;
            if (handler != null) handler(line);
        }
    }
}
