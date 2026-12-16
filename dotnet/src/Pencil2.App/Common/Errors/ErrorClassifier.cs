using System.Net.Http;
using System.Printing;
using System.Reflection;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.App.Common.Errors;

public enum ErrorKind
{
    Cancelled,
    Expected,
    Known,
    Unexpected,
}

public sealed record ErrorClassification(ErrorKind Kind, Exception Root, string? MessageKey);

public static class ErrorClassifier
{
    // HttpClient wraps request timeouts in TaskCanceledException. Let the usual
    // error handlers present those while keeping superseded operations silent.
    internal static bool IsCancellation(OperationCanceledException exception) =>
        exception.InnerException is not TimeoutException;

    public static ErrorClassification Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        Exception root = exception;
        while (root is TargetInvocationException { InnerException: { } inner })
        {
            root = inner;
        }

        if (root is AggregateException agg)
        {
            return ClassifyAggregate(agg);
        }

        return root switch
        {
            OperationCanceledException { InnerException: TimeoutException timeout } => new(ErrorKind.Known, timeout, KnownFailureKeys.ServerTimeout),
            OperationCanceledException => new(ErrorKind.Cancelled, root, null),
            TimeoutException => new(ErrorKind.Known, root, KnownFailureKeys.ServerTimeout),
            HttpRequestException => new(ErrorKind.Known, root, KnownFailureKeys.ServerConnectionFailed),
            Pencil2ApiException apiEx => ClassifyApiException(apiEx),
            UserFacingException => new(ErrorKind.Expected, root, null),
            _ => ClassifyInnerChain(root),
        };
    }

    private static ErrorClassification ClassifyAggregate(AggregateException agg)
    {
        AggregateException flat = agg.Flatten();
        if (flat.InnerExceptions.Count == 0)
        {
            return new(ErrorKind.Unexpected, agg, null);
        }

        ErrorClassification? highest = null;
        foreach (Exception inner in flat.InnerExceptions)
        {
            ErrorClassification candidate = Classify(inner);
            if (candidate.Kind == ErrorKind.Cancelled)
            {
                continue;
            }

            if (highest is null || candidate.Kind > highest.Kind)
            {
                highest = candidate;
                if (highest.Kind == ErrorKind.Unexpected)
                {
                    break;
                }
            }
        }

        return highest ?? new(ErrorKind.Cancelled, agg, null);
    }

    private static ErrorClassification ClassifyInnerChain(Exception root)
    {
        for (Exception? curr = root; curr is not null; curr = curr.InnerException)
        {
            string? key = MapDbFailure(DbFailureClassifier.Classify(curr)) ?? curr switch
            {
                UnauthorizedAccessException => KnownFailureKeys.FileAccessDenied,
                PrintSystemException => KnownFailureKeys.PrintFailed,
                FileNotFoundException or DirectoryNotFoundException or PathTooLongException => KnownFailureKeys.FileNotFound,
                IOException io => MapWin32Io(io.HResult),
                _ => null,
            };

            if (key is not null)
            {
                return new(ErrorKind.Known, curr, key);
            }
        }

        return new(ErrorKind.Unexpected, root, null);
    }

    private static string? MapDbFailure(DbFailure failure) => failure switch
    {
        DbFailure.Busy => KnownFailureKeys.DatabaseBusy,
        DbFailure.ReadOnly => KnownFailureKeys.DatabaseReadOnly,
        DbFailure.DiskFull => KnownFailureKeys.DiskFull,
        DbFailure.Damaged => KnownFailureKeys.DatabaseDamaged,
        DbFailure.Duplicate => KnownFailureKeys.DuplicateRecord,
        DbFailure.RelatedRecord => KnownFailureKeys.RelatedRecordConflict,
        DbFailure.InvalidData => KnownFailureKeys.InvalidData,
        DbFailure.ConcurrentChange => KnownFailureKeys.ConcurrentChange,
        _ => null,
    };

    private static string? MapWin32Io(int hresult) =>
        (hresult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000)
            ? (hresult & 0xFFFF) switch
            {
                2 or 3 or 206 => KnownFailureKeys.FileNotFound,
                5 or 19 => KnownFailureKeys.FileAccessDenied,
                32 or 33 => KnownFailureKeys.FileInUse,
                39 or 112 => KnownFailureKeys.DiskFull,
                _ => null,
            }
            : null;

    private static ErrorClassification ClassifyApiException(Pencil2ApiException apiEx) => apiEx switch
    {
        _ when string.Equals(apiEx.ErrorCode, "DB_BUSY", StringComparison.OrdinalIgnoreCase) =>
            new(ErrorKind.Known, apiEx, KnownFailureKeys.DatabaseBusy),
        _ when (int)apiEx.StatusCode >= 500 =>
            new(ErrorKind.Known, apiEx, KnownFailureKeys.ServerUnavailable),
        _ => new(ErrorKind.Expected, apiEx, string.IsNullOrWhiteSpace(apiEx.ErrorCode) ? null : $"Errors.{apiEx.ErrorCode}"),
    };
}
