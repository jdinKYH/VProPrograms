using System;
using System.Threading;
using System.Windows.Forms;

namespace ThreadTest
{
    /// <summary>
    /// VProSTD_MultiCAM 0단계 시험 프로그램.
    /// 알아낼 것: 화면 스레드에서 만든 카메라(AcqFifo)를 다른 스레드에서 써도 되는지,
    ///            채널 전용 스레드에서 카메라를 열고 쓰면 되는지, 숨긴 Display 로 결과 이미지를 만들 수 있는지.
    ///
    /// 실행:  ThreadTest.exe                         → 시험 화면 (장비 PC, 카메라 1대)
    ///        ThreadTest.exe /displaytest <이미지>   → 시험 F(숨긴 Display)만 하고 끝냄 (카메라 필요 없음)
    /// </summary>
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += Application_ThreadException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string displayTestImage = null;
            if (args.Length >= 2 && string.Equals(args[0], "/displaytest", StringComparison.OrdinalIgnoreCase))
            {
                displayTestImage = args[1];
            }

            Application.Run(new TestForm(displayTestImage));
        }

        private static void Application_ThreadException(object sender, ThreadExceptionEventArgs e)
        {
            TestLog.Write("[오류] 화면 스레드 예외: " + e.Exception);
            MessageBox.Show("예기치 않은 오류:\n" + e.Exception.Message, "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            TestLog.Write("[오류] 처리되지 않은 예외: " + e.ExceptionObject);
        }
    }
}
