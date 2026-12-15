namespace Haspra.Core.Common;

public interface IHaspraResult
{
    bool IsSuccess { get; }
    bool IsFailure { get; }
    HaspraError? Error { get; }
}

public interface IHaspraResultFactory<out TSelf>
{
    static abstract TSelf CreateFailure(HaspraError error);
}

public sealed class Result : IHaspraResult, IHaspraResultFactory<Result>
{
    private Result(bool isSuccess, HaspraError? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public HaspraError? Error { get; }

    public static Result Success() => new(true, null);

    public static Result Failure(HaspraError error) => new(false, error);

    public static Result Failure(
        string errorCode,
        int gate,
        string message,
        bool retryable = false,
        IReadOnlyDictionary<string, string[]>? validationErrors = null) =>
        new(false, new HaspraError(errorCode, gate, message, retryable, validationErrors));

    public static Result CreateFailure(HaspraError error) => Failure(error);
}

public sealed class Result<T> : IHaspraResult, IHaspraResultFactory<Result<T>>
{
    private Result(bool isSuccess, T? value, HaspraError? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public T? Value { get; }
    public HaspraError? Error { get; }

    public static Result<T> Success(T value) => new(true, value, null);

    public static Result<T> Failure(HaspraError error) => new(false, default, error);

    public static Result<T> Failure(
        string errorCode,
        int gate,
        string message,
        bool retryable = false,
        IReadOnlyDictionary<string, string[]>? validationErrors = null) =>
        new(false, default, new HaspraError(errorCode, gate, message, retryable, validationErrors));

    public static Result<T> CreateFailure(HaspraError error) => Failure(error);
}
