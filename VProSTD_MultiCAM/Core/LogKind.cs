namespace VProSTD_MultiCAM
{
    /// <summary>
    /// Log 한 줄의 종류. 종류마다 글자색이 다르다.
    /// </summary>
    public enum LogKind
    {
        Info,       // 일반 (흰색)
        Ok,         // OK 판정 (초록)
        Ng,         // NG 판정 / 오류 (빨강)
        Warning     // 경고 (주황)
    }
}
