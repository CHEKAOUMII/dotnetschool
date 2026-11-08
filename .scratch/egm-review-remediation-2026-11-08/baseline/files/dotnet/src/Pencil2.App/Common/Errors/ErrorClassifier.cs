using System.IO;
using System.Reflection;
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
                if (flat.InnerExceptions.Count > 0 && flat.InnerExceptions.All(e => e is OperationCanceledException))
                {
                    return new ErrorClassification(ErrorKind.Cancelled, agg, null);
                }

                Exception? nonCancellation = flat.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException);
                if (nonCancellation != null)
                {
                    current = nonCancellation;
                    continue;
                }

                return new ErrorClassification(ErrorKind.Unexpected, agg, null);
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
            return new ErrorClassification(ErrorKind.Cancelled, root, null);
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

            if (curr is IOException io)
            {
                int code = io.HResult & 0xFFFF;
                if (code is 32 or 33)
                {
                    return new ErrorClassification(ErrorKind.Known, curr, KnownFailureKeys.FileInUse);
                }

                if (code is 39 or 112)
                {
                    return new ErrorClassification(ErrorKind.Known, curr, KnownFailureKeys.DiskFull);
                }
            }
        }

        return new ErrorClassification(ErrorKind.Unexpected, root, null);
    }
}
