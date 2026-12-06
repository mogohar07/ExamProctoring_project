using ExamProctoring.Application.Auth;
using FluentValidation;

namespace ExamProctoring.Application.Accounts;

// PUT /api/admin/accounts/{id}: the editable details of a Student or Instructor. The role is never changed.
public sealed record UpdateAccountRequest(string? FullName, string? Email);

public sealed class UpdateAccountRequestValidator : AbstractValidator<UpdateAccountRequest>
{
    public UpdateAccountRequestValidator()
    {
        RuleFor(r => r.FullName).ValidFullName();
        RuleFor(r => r.Email).ValidEmail();
    }
}

// One identity document as an Admin sees it on the dedicated, audited endpoint. Never part of account lists.
public sealed record IdentityDocumentResponse(Guid Id, string Kind, string Number, string ContentType, long SizeBytes, DateTimeOffset UploadedAt)
{
    public override string ToString() => $"IdentityDocumentResponse {{ Id = {Id}, Kind = {Kind} }}";
}

public sealed record IdentityDocumentImage(byte[] Content, string ContentType);

// POST /api/admin/accounts/{id}/identity-documents (multipart/form-data: kind, number, image).
public sealed record AddIdentityDocumentRequest(string? Kind, string? Number, UploadedFile? Image)
{
    public override string ToString() => "AddIdentityDocumentRequest { }";
}
