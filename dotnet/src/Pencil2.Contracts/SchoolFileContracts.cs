using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.Contracts;

public sealed record StudentTransferLinkRequest(string SchoolYear, MovementType Direction);
public sealed record StudentTransferDocumentsRequest(string SchoolYear, MovementType Direction, int TransferId, StudentTransferDocuments Documents);
public sealed record SchoolFileAdoptionRequest(string SchoolYear, MovementType Direction, int LetterId, DateTime ExpectedUpdatedAt);
public sealed record SchoolFileDispatchRequest(string SchoolYear, MovementType Direction, Guid BatchId, string Reference, DateOnly Date);
public sealed record SchoolFileReceiptRequest(string SchoolYear, int LetterId, string? Reference, DateOnly Date);
