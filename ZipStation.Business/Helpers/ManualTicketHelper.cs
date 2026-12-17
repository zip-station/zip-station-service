using ZipStation.Business.Repositories;
using ZipStation.Models.Entities;
using ZipStation.Models.Enums;

namespace ZipStation.Business.Helpers;

/// Logic for agent-created ("New Ticket") tickets, kept out of the controller so it can be tested.
public static class ManualTicketHelper
{
    /// Finds the project's customer by email or creates one, and bumps its ticket counts —
    /// mirroring what the intake paths do. Returns null when no customer email was given.
    public static async Task<Customer?> GetOrCreateCustomerAsync(
        ICustomerRepository customerRepository,
        string companyId,
        string projectId,
        string? customerEmail,
        string? customerName)
    {
        if (string.IsNullOrWhiteSpace(customerEmail))
            return null;

        var email = customerEmail.Trim();
        var name = customerName?.Trim();

        var customer = await customerRepository.GetByEmailAndProjectAsync(email, projectId);
        if (customer == null)
        {
            customer = new Customer
            {
                CompanyId = companyId,
                ProjectId = projectId,
                Email = email,
                Name = name ?? string.Empty
            };
            customer = await customerRepository.CreateAsync(customer);
        }
        else if (string.IsNullOrWhiteSpace(customer.Name) && !string.IsNullOrWhiteSpace(name))
        {
            customer.Name = name;
        }

        customer.TotalTicketCount++;
        customer.OpenTicketCount++;
        return await customerRepository.UpdateAsync(customer);
    }

    /// The create form's message is the customer's description of the issue, so when a customer
    /// email is present it is attributed to the customer — not the agent who filled in the form.
    /// With no customer email it falls back to an agent-authored message.
    public static TicketMessage BuildInitialMessage(
        Ticket ticket,
        string body,
        string? bodyHtml,
        User? agent,
        PatContext? pat = null)
    {
        var fromCustomer = !string.IsNullOrWhiteSpace(ticket.CustomerEmail);
        return new TicketMessage
        {
            TicketId = ticket.Id,
            CompanyId = ticket.CompanyId,
            ProjectId = ticket.ProjectId,
            Body = body,
            BodyHtml = bodyHtml,
            IsInternalNote = false,
            AuthorUserId = fromCustomer ? null : agent?.Id,
            AuthorName = fromCustomer ? ticket.CustomerName : agent?.DisplayName,
            AuthorEmail = fromCustomer ? ticket.CustomerEmail : agent?.Email,
            ViaTokenId = fromCustomer ? null : pat?.Id,
            ViaTokenName = fromCustomer ? null : pat?.Name,
            Source = fromCustomer ? MessageSource.Customer : MessageSource.Agent
        };
    }
}
