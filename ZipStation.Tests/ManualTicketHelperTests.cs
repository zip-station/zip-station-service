using MongoDB.Bson;
using MongoDB.Driver;
using ZipStation.Business.Helpers;
using ZipStation.Business.Repositories;
using ZipStation.Models.Entities;
using ZipStation.Models.Responses;
using ZipStation.Models.SearchProfiles;
using Xunit;

namespace ZipStation.Tests;

public class ManualTicketHelperTests
{
    private const string CompanyId = "company1";
    private const string ProjectId = "project1";

    [Fact]
    public async Task GetOrCreateCustomer_NewEmail_CreatesCustomerWithNameAndCounts()
    {
        var repo = new FakeCustomerRepository();

        var customer = await ManualTicketHelper.GetOrCreateCustomerAsync(
            repo, CompanyId, ProjectId, "  viv@privaterelay.appleid.com ", " Viv ");

        Assert.NotNull(customer);
        var stored = Assert.Single(repo.Items);
        Assert.Same(stored, customer);
        Assert.Equal("viv@privaterelay.appleid.com", stored.Email);
        Assert.Equal("Viv", stored.Name);
        Assert.Equal(CompanyId, stored.CompanyId);
        Assert.Equal(ProjectId, stored.ProjectId);
        Assert.Equal(1, stored.TotalTicketCount);
        Assert.Equal(1, stored.OpenTicketCount);
    }

    [Fact]
    public async Task GetOrCreateCustomer_ExistingEmail_LinksInsteadOfDuplicating()
    {
        var repo = new FakeCustomerRepository();
        var existing = new Customer
        {
            CompanyId = CompanyId, ProjectId = ProjectId, Email = "viv@x.com", Name = "Vivian",
            TotalTicketCount = 2, OpenTicketCount = 1
        };
        repo.Items.Add(existing);

        var customer = await ManualTicketHelper.GetOrCreateCustomerAsync(repo, CompanyId, ProjectId, "viv@x.com", "Viv");

        Assert.Same(existing, customer);
        Assert.Single(repo.Items);
        Assert.Equal("Vivian", existing.Name); // existing name is not overwritten
        Assert.Equal(3, existing.TotalTicketCount);
        Assert.Equal(2, existing.OpenTicketCount);
    }

    [Fact]
    public async Task GetOrCreateCustomer_ExistingWithBlankName_FillsName()
    {
        var repo = new FakeCustomerRepository();
        var existing = new Customer { CompanyId = CompanyId, ProjectId = ProjectId, Email = "viv@x.com" };
        repo.Items.Add(existing);

        await ManualTicketHelper.GetOrCreateCustomerAsync(repo, CompanyId, ProjectId, "viv@x.com", "Viv");

        Assert.Equal("Viv", existing.Name);
    }

    [Fact]
    public async Task GetOrCreateCustomer_SameEmailOtherProject_CreatesSeparateCustomer()
    {
        var repo = new FakeCustomerRepository();
        repo.Items.Add(new Customer { CompanyId = CompanyId, ProjectId = "otherProject", Email = "viv@x.com" });

        await ManualTicketHelper.GetOrCreateCustomerAsync(repo, CompanyId, ProjectId, "viv@x.com", "Viv");

        Assert.Equal(2, repo.Items.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetOrCreateCustomer_NoEmail_ReturnsNullAndCreatesNothing(string? email)
    {
        var repo = new FakeCustomerRepository();

        var customer = await ManualTicketHelper.GetOrCreateCustomerAsync(repo, CompanyId, ProjectId, email, "Viv");

        Assert.Null(customer);
        Assert.Empty(repo.Items);
    }

    [Fact]
    public void BuildInitialMessage_WithCustomer_AttributesToCustomerNotAgent()
    {
        var ticket = new Ticket
        {
            CompanyId = CompanyId, ProjectId = ProjectId,
            CustomerName = "Viv", CustomerEmail = "viv@x.com"
        };
        var agent = new User { DisplayName = "Jordan Wagner", Email = "agent@company.com" };

        var message = ManualTicketHelper.BuildInitialMessage(ticket, "Is it a bug?", "<p>Is it a bug?</p>", agent);

        Assert.Equal(MessageSource.Customer, message.Source);
        Assert.Equal("Viv", message.AuthorName);
        Assert.Equal("viv@x.com", message.AuthorEmail);
        Assert.Null(message.AuthorUserId);
        Assert.False(message.IsInternalNote);
        Assert.Equal(ticket.Id, message.TicketId);
        Assert.Equal("Is it a bug?", message.Body);
        Assert.Equal("<p>Is it a bug?</p>", message.BodyHtml);
    }

    [Fact]
    public void BuildInitialMessage_WithoutCustomer_FallsBackToAgent()
    {
        var ticket = new Ticket { CompanyId = CompanyId, ProjectId = ProjectId };
        var agent = new User { DisplayName = "Jordan Wagner", Email = "agent@company.com" };

        var message = ManualTicketHelper.BuildInitialMessage(ticket, "Internal task", null, agent);

        Assert.Equal(MessageSource.Agent, message.Source);
        Assert.Equal("Jordan Wagner", message.AuthorName);
        Assert.Equal("agent@company.com", message.AuthorEmail);
        Assert.Equal(agent.Id, message.AuthorUserId);
    }

    private sealed class FakeCustomerRepository : ICustomerRepository
    {
        public List<Customer> Items { get; } = new();

        public Task<Customer?> GetByEmailAndProjectAsync(string email, string projectId) =>
            Task.FromResult(Items.FirstOrDefault(c => c.Email == email && c.ProjectId == projectId && !c.IsVoid));

        public Task<Customer> CreateAsync(Customer entity)
        {
            if (string.IsNullOrEmpty(entity.Id)) entity.Id = ObjectId.GenerateNewId().ToString();
            Items.Add(entity);
            return Task.FromResult(entity);
        }

        public Task<Customer> UpdateAsync(Customer entity) => Task.FromResult(entity);

        public Task<List<Customer>> GetByCompanyIdAsync(string companyId) => throw new NotImplementedException();
        public Task<List<Customer>> GetByProjectIdAsync(string projectId) => throw new NotImplementedException();
        public Task<Customer?> GetAsync(string id) => throw new NotImplementedException();
        public Task<Customer> RemoveAsync(string id) => throw new NotImplementedException();
        public Task<Customer> UpsertAsync(Customer entity) => throw new NotImplementedException();
        public Task<long> CountAsync() => throw new NotImplementedException();
        public IMongoCollection<Customer> GetCollection() => throw new NotImplementedException();
        public Task<PaginatedResponse<Customer>> GetPaginatedResults(FilterDefinition<Customer> filter, BaseSearchProfile searchProfile) => throw new NotImplementedException();
        public Task<PaginatedResponse<Customer>> GetPaginatedResults(IAggregateFluent<Customer> aggregation, BaseSearchProfile searchProfile) => throw new NotImplementedException();
    }
}
