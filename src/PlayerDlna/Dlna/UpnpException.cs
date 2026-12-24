namespace PlayerDlna.Dlna;

public class UpnpException : Exception
{
    public int ErrorCode { get; }
    public string ErrorDescription { get; }

    public UpnpException(int errorCode, string errorDescription) : base(errorDescription)
    {
        ErrorCode = errorCode;
        ErrorDescription = errorDescription;
    }
}
