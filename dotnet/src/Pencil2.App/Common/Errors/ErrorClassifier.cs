using System.IO;
using System.Net;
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
    public static ErrorClassification Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        Exception current = exception;
        while (true)
        {
            if (current is AggregateException agg)
            {
                AggregateException flat = agg.Flatten();
                if (flat.InnerExceptions.Count == 0)
                {
                    return new ErrorClassification(ErrorKind.Unexpected, agg, null);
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

                return highest ?? new ErrorClassification(ErrorKind.Cancelled, agg, null);
            }

            if (current is TargetInvocationException tie && tie.InnerException != null)
            {
                current = tie.InnerException;
                continue;
            }

            break;
        }

        Exception root = current;

        if (root is OperationCanceledException)
        {
            if (root is TaskCanceledException && root.InnerException is TimeoutException timeoutEx)
            {
                return new ErrorClassification(ErrorKind.Known, timeoutEx, KnownFailureKeys.ServerTimeout);
            }

            return new ErrorClassification(ErrorKind.Cancelled, root, null);
        }

        if (root is TimeoutException)
        {
            return new ErrorClassification(ErrorKind.Known, root, KnownFailureKeys.ServerTimeout);
        }

        if (root is HttpRequestException)
        {
            return new ErrorClassification(ErrorKind.Known, root, KnownFailureKeys.ServerConnectionFailed);
        }

        if (root is Pencil2ApiException apiEx)
        {
            return ClassifyApiException(apiEx);
        }

        if (root is UserFacingException)
        {
            return new ErrorClassification(ErrorKind.Expected, root, null);
        }

        for (Exception? curr = root; curr != null; curr = curr.InnerException)
        {
            DbFailure dbFailure = DbFailureClassifier.Classify(curr);
            string? key = dbFailure switch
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

            if (key != null)
            {
                return new ErrorClassification(ErrorKind.Known, curr, key);
            }

            if (curr is UnauthorizedAccessException)
            {
                return new ErrorClassification(ErrorKind.Known, curr, KnownFailureKeys.FileAccessDenied);
            }

            if (curr is PrintSystemException)
            {
                return new ErrorClassification(ErrorKind.Known, curr, KnownFailureKeys.PrintFailed);
            }

            if (curr is FileNotFoundException or DirectoryNotFoundException or PathTooLongException)
            {
                return new ErrorClassification(ErrorKind.Known, curr, KnownFailureKeys.FileNotFound);
            }

            if (curr is IOException io
                && (io.HResult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000))
            {
                string? ioKey = (io.HResult & 0xFFFF) switch
                {
                    2 or 3 or 206 => KnownFailureKeys.FileNotFound,
                    5 or 19 => KnownFailureKeys.FileAccessDenied,
                    32 or 33 => KnownFailureKeys.FileInUse,
                    39 or 112 => KnownFailureKeys.DiskFull,
                    _ => null,
                };

                if (ioKey != null)
                {
                    return new ErrorClassification(ErrorKind.Known, curr, ioKey);
                }
            }
        }

        return new ErrorClassification(ErrorKind.Unexpected, root, null);
    }

    private static ErrorClassification ClassifyApiException(Pencil2ApiException apiEx)
    {
        if (string.Equals(apiEx.ErrorCode, "DB_BUSY", StringComparison.OrdinalIgnoreCase)
            || apiEx.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return new ErrorClassification(ErrorKind.Known, apiEx, KnownFailureKeys.DatabaseBusy);
        }

        if ((int)apiEx.StatusCode >= 500)
        {
            return new ErrorClassification(ErrorKind.Known, apiEx, KnownFailureKeys.ServerUnavailable);
        }

        string? codeKey = !string.IsNullOrWhiteSpace(apiEx.ErrorCode)
            ? $"Errors.{apiEx.ErrorCode}"
            : null;
        return new ErrorClassification(ErrorKind.Expected, apiEx, codeKey);
    }
}
