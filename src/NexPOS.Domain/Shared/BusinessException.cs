namespace NexPOS.Domain.Shared;

/// <summary>
/// 业务与基础受控异常，携带明确错误码供上层事务回滚与界面提示。
/// </summary>
public sealed class BusinessException : Exception
{
    public BizErrorCode ErrorCode { get; }
    public string Code { get; }

    public BusinessException(BizErrorCode errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        Code = errorCode.ToCodeString();
    }

    public BusinessException(string code, string message, BizErrorCode errorCode = BizErrorCode.UnknownError, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        Code = string.IsNullOrWhiteSpace(code) ? errorCode.ToCodeString() : code;
    }
}
