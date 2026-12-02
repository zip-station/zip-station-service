namespace ZipStation.Models.Responses;

public class TicketDetailResponse
{
    public TicketResponse Ticket { get; set; } = new();
    public List<TicketMessageResponse> Messages { get; set; } = new();
    public List<TicketResponse> LinkedTickets { get; set; } = new();

    /// The ticket's customer record (matched by email within the project), including
    /// ExternalUserId, Tags and Properties. Null when there is no matching customer or the
    /// caller lacks the CustomersView permission.
    public CustomerResponse? Customer { get; set; }
}
