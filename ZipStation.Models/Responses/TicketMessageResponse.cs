using ZipStation.Models.Entities;

namespace ZipStation.Models.Responses;

public class TicketMessageResponse
{
    public string Id { get; set; } = string.Empty;
    public string TicketId { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? BodyHtml { get; set; }
    public bool IsInternalNote { get; set; }
    public string? AuthorUserId { get; set; }
    public string? AuthorName { get; set; }
    public string? AuthorEmail { get; set; }
    public string? ViaTokenId { get; set; }
    public string? ViaTokenName { get; set; }
    public MessageSource Source { get; set; }
    public MessageSendStatus SendStatus { get; set; }
    public string? SendError { get; set; }
    public long SentOnDateTime { get; set; }
    public long CreatedOnDateTime { get; set; }
    public long UpdatedOnDateTime { get; set; }
    public List<MessageAttachmentResponse>? Attachments { get; set; }
}

public class MessageAttachmentResponse
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }

    /// Presigned download/stream URL. Only populated where the endpoint pays the cost of
    /// generating it (e.g. kanban card detail); null elsewhere.
    public string? Url { get; set; }
}
