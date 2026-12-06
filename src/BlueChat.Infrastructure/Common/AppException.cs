namespace BlueChat.Infrastructure.Common;

/// <summary>A failure with a stable machine code; the API maps it to RFC 7807 with a localised title.</summary>
public sealed class AppException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;

    public string Code { get; } = code;

    public static AppException NotFound(string code = "not_found") => new(404, code);

    public static AppException Forbidden(string code = "forbidden") => new(403, code);

    public static AppException Conflict(string code) => new(409, code);

    public static AppException BadRequest(string code) => new(400, code);

    public static AppException Unauthorized(string code) => new(401, code);
}
