using Asp.Versioning;
using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZipStation.Business.Gateways;
using ZipStation.Business.Helpers;
using ZipStation.Business.Repositories;
using ZipStation.Models.CommandModels;
using ZipStation.Models.Entities;
using ZipStation.Models.Enums;
using ZipStation.Models.Responses;
using ZipStation.Models.SearchProfiles;
using ZipStation.Business.Services;
using MongoDB.Driver;

namespace ZipStation.Api.Controllers.v1;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/companies/{companyId}/tickets")]
[Authorize]
public class TicketsController : BaseController
{
    private readonly ILogger<TicketsController> _logger;
    private readonly ITicketRepository _ticketRepository;
    private readonly ITicketMessageRepository _ticketMessageRepository;
    private readonly IUserRepository _userRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly ITicketIdCounterRepository _ticketIdCounterRepository;
    private readonly ITicketDraftRepository _ticketDraftRepository;
    private readonly IMapper _mapper;
    private readonly IAppUser _appUser;
    private readonly ITicketGateway _ticketGateway;
    private readonly IEmailService _emailService;
    private readonly IAuditService _auditService;
    private readonly IAlertService _alertService;
    private readonly IFileStorageService _fileStorageService;
    private readonly IMongoDatabase _database;
    private readonly IMaxEnrichmentService _maxEnrichmentService;
    private readonly IMaxTaskRepository _maxTaskRepository;
    private readonly IUserLookupService _userLookupService;
    private readonly ICustomerRepository _customerRepository;
    private readonly ICustomerGateway _customerGateway;

    public TicketsController(
        ILogger<TicketsController> logger,
        ITicketRepository ticketRepository,
        ITicketMessageRepository ticketMessageRepository,
        IUserRepository userRepository,
        IProjectRepository projectRepository,
        ITicketIdCounterRepository ticketIdCounterRepository,
        ITicketDraftRepository ticketDraftRepository,
        IMapper mapper,
        IAppUser appUser,
        ITicketGateway ticketGateway,
        IEmailService emailService,
        IAuditService auditService,
        IAlertService alertService,
        IFileStorageService fileStorageService,
        IMongoDatabase database,
        IMaxEnrichmentService maxEnrichmentService,
        IMaxTaskRepository maxTaskRepository,
        IUserLookupService userLookupService,
        ICustomerRepository customerRepository,
        ICustomerGateway customerGateway)
    {
        _logger = logger;
        _ticketRepository = ticketRepository;
        _ticketMessageRepository = ticketMessageRepository;
        _userRepository = userRepository;
        _projectRepository = projectRepository;
        _ticketIdCounterRepository = ticketIdCounterRepository;
        _ticketDraftRepository = ticketDraftRepository;
        _mapper = mapper;
        _appUser = appUser;
        _ticketGateway = ticketGateway;
        _emailService = emailService;
        _auditService = auditService;
        _alertService = alertService;
        _fileStorageService = fileStorageService;
        _database = database;
        _maxEnrichmentService = maxEnrichmentService;
        _maxTaskRepository = maxTaskRepository;
        _userLookupService = userLookupService;
        _customerRepository = customerRepository;
        _customerGateway = customerGateway;
    }

    [HttpGet]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(PaginatedResponse<TicketResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListTickets(
        string companyId,
        [FromQuery] string? projectId = null,
        [FromQuery] List<TicketStatus>? status = null,
        [FromQuery] TicketPriority? priority = null,
        [FromQuery] string? query = null,
        [FromQuery] string? assignedTo = null,
        [FromQuery] int page = 1,
        [FromQuery] int resultsPerPage = 25)
    {
        try
        {
            var gatewayResponse = await _ticketGateway.CanListTicketsAsync(companyId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var filter = Builders<Ticket>.Filter.Eq(t => t.CompanyId, companyId);

            if (!string.IsNullOrEmpty(projectId))
                filter &= Builders<Ticket>.Filter.Eq(t => t.ProjectId, projectId);

            if (status != null && status.Count > 0)
                filter &= Builders<Ticket>.Filter.In(t => t.Status, status);

            if (priority.HasValue)
                filter &= Builders<Ticket>.Filter.Eq(t => t.Priority, priority.Value);

            // Assignment filter
            if (assignedTo == "me")
            {
                var currentUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
                if (currentUser != null)
                    filter &= Builders<Ticket>.Filter.Eq(t => t.AssignedToUserId, currentUser.Id);
            }
            else if (assignedTo == "unassigned")
                filter &= Builders<Ticket>.Filter.Eq(t => t.AssignedToUserId, null);
            else if (!string.IsNullOrEmpty(assignedTo))
                filter &= Builders<Ticket>.Filter.Eq(t => t.AssignedToUserId, assignedTo);

            // Search across subject, customerName, customerEmail, ticketNumber
            // Each word must match at least one field (AND between words, OR between fields)
            if (!string.IsNullOrWhiteSpace(query))
            {
                var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var term in terms)
                {
                    var regex = new MongoDB.Bson.BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(term), "i");
                    var termFilters = new List<FilterDefinition<Ticket>>
                    {
                        Builders<Ticket>.Filter.Regex(t => t.Subject, regex),
                        Builders<Ticket>.Filter.Regex(t => t.CustomerEmail, regex),
                        Builders<Ticket>.Filter.Regex(t => t.CustomerName, regex)
                    };

                    // Try numeric match for ticket number
                    if (long.TryParse(term.TrimStart('0'), out var ticketNum) && ticketNum > 0)
                        termFilters.Add(Builders<Ticket>.Filter.Eq(t => t.TicketNumber, ticketNum));

                    filter &= Builders<Ticket>.Filter.Or(termFilters);
                }
            }

            var searchProfile = new BaseSearchProfile
            {
                Page = page,
                ResultsPerPage = resultsPerPage,
                OrderByFieldName = "createdOnDateTime",
                OrderByAscending = false
            };

            var result = await _ticketRepository.GetPaginatedResults(filter, searchProfile);

            return Ok(new PaginatedResponse<TicketResponse>
            {
                TotalResultCount = result.TotalResultCount,
                Results = _mapper.Map<List<TicketResponse>>(result.Results)
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing tickets for company {CompanyId}", companyId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpGet("{id}")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketDetailResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTicket(string companyId, string id)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanGetTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var messages = await _ticketMessageRepository.GetByTicketIdAsync(id);

            var linkedTickets = new List<Ticket>();
            foreach (var linkedId in ticket.LinkedTicketIds)
            {
                var linked = await _ticketRepository.GetAsync(linkedId);
                if (linked != null && linked.CompanyId == companyId)
                    linkedTickets.Add(linked);
            }

            var messageResponses = _mapper.Map<List<TicketMessageResponse>>(messages);
            if (messages.Any(m => m.Attachments?.Count > 0))
            {
                var project = await _projectRepository.GetAsync(ticket.ProjectId);
                PopulateAttachmentUrls(messages, messageResponses, project?.Settings?.FileStorage);
            }

            // Include the customer record (external user id, tags, properties) for callers allowed to see
            // customers, so the UI, Max and MCP agents get it alongside the ticket.
            CustomerResponse? customerResponse = null;
            if (!string.IsNullOrWhiteSpace(ticket.CustomerEmail))
            {
                var customerGatewayResponse = await _customerGateway.CanGetCustomerAsync(companyId);
                if (customerGatewayResponse.ResponseStatus == GatewayResponseCodes.Ok)
                {
                    var customer = await _customerRepository.GetByEmailAndProjectAsync(ticket.CustomerEmail, ticket.ProjectId);
                    if (customer != null && customer.CompanyId == companyId)
                        customerResponse = _mapper.Map<CustomerResponse>(customer);
                }
            }

            return Ok(new TicketDetailResponse
            {
                Ticket = _mapper.Map<TicketResponse>(ticket),
                Messages = messageResponses,
                LinkedTickets = _mapper.Map<List<TicketResponse>>(linkedTickets),
                Customer = customerResponse
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BadRequestResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateTicket(string companyId, [FromBody] CreateTicketRequest request)
    {
        try
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);

            var gatewayResponse = await _ticketGateway.CanCreateTicketAsync(companyId, request.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            // Auto-generate ticket number
            var project = await _projectRepository.GetAsync(request.ProjectId);
            if (project == null)
                return BadRequest(new BadRequestResponse { Message = "Project not found" });

            var ticketIdSettings = project.Settings?.TicketId ?? new TicketIdSettings();
            var ticketNumber = await GenerateTicketNumberAsync(request.ProjectId, ticketIdSettings);

            // Generate display ID based on format settings
            var displayId = GenerateDisplayId(ticketNumber, ticketIdSettings);

            // Auto-generate subject from template if not provided
            var subject = string.IsNullOrWhiteSpace(request.Subject)
                ? ticketIdSettings.SubjectTemplate
                    .Replace("{ProjectName}", project.Name)
                    .Replace("{TicketId}", displayId)
                    .Replace("{TicketNumber}", ticketNumber.ToString())
                : request.Subject;

            var ticket = new Ticket
            {
                CompanyId = companyId,
                ProjectId = request.ProjectId,
                TicketNumber = ticketNumber,
                Subject = subject,
                Status = TicketStatus.Open,
                Priority = request.Priority,
                CustomerName = request.CustomerName,
                CustomerEmail = request.CustomerEmail,
                Tags = request.Tags ?? new List<string>()
            };

            var currentUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
            ticket.CreatedByUserId = currentUser?.Id;

            // Get or create the customer record (same as the intake paths)
            var customer = await ManualTicketHelper.GetOrCreateCustomerAsync(
                _customerRepository, companyId, request.ProjectId, request.CustomerEmail, request.CustomerName);
            if (customer != null)
            {
                ticket.CustomerEmail = customer.Email;
                ticket.CustomerName = string.IsNullOrWhiteSpace(request.CustomerName) ? customer.Name : request.CustomerName.Trim();
            }

            var hasBody = !string.IsNullOrWhiteSpace(request.Body);
            if (hasBody)
                ticket.LastMessageSource = customer != null ? MessageSource.Customer : MessageSource.Agent;

            var created = await _ticketRepository.CreateAsync(ticket);

            if (hasBody)
            {
                var message = ManualTicketHelper.BuildInitialMessage(created, request.Body!, request.BodyHtml, currentUser, _appUser.Pat);
                await _ticketMessageRepository.CreateAsync(message);
            }

            _logger.LogInformation("Ticket created: {TicketId} in project {ProjectId}", created.Id, created.ProjectId);
            await _auditService.LogAsync(companyId, request.ProjectId, "Created", "Ticket", created.Id, _appUser, $"Subject: {subject}");

            // Resolve the customer's external user id (fire-and-forget; service never throws)
            _ = Task.Run(() => _userLookupService.LookupAndStoreAsync(project, ticket.CustomerEmail));

            // Fire alerts asynchronously (don't block the response)
            _ = Task.Run(async () =>
            {
                try
                {
                    await _alertService.FireAlertsAsync(companyId, request.ProjectId, AlertTriggerType.NewTicket, null, new Dictionary<string, string>
                    {
                        { "ticketId", created.Id },
                        { "subject", subject },
                        { "customerEmail", request.CustomerEmail ?? "" },
                        { "projectName", project.Name }
                    });
                }
                catch { }
            });

            // Fire Max enrichment (fire-and-forget; service has its own try/catch)
            var enrichTicketId = created.Id;
            _ = Task.Run(async () => { try { await _maxEnrichmentService.EnrichTicketAsync(enrichTicketId); } catch { } });

            return Ok(_mapper.Map<TicketResponse>(created));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating ticket in company {CompanyId}", companyId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost("{id}/messages")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketMessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> AddMessage(string companyId, string id, [FromBody] TicketMessageCommandModel commandModel)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanAddMessageAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var currentUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);

            var message = new TicketMessage
            {
                TicketId = id,
                CompanyId = companyId,
                ProjectId = ticket.ProjectId,
                Body = commandModel.Body,
                BodyHtml = commandModel.BodyHtml,
                IsInternalNote = commandModel.IsInternalNote,
                AuthorUserId = currentUser?.Id,
                AuthorName = currentUser?.DisplayName,
                AuthorEmail = currentUser?.Email,
                ViaTokenId = _appUser.Pat?.Id,
                ViaTokenName = _appUser.Pat?.Name,
                Source = MessageSource.Agent
            };

            // If this is a reply (not internal note) and ticket has a customer email, check if SMTP is configured
            if (!commandModel.IsInternalNote && !string.IsNullOrEmpty(ticket.CustomerEmail))
            {
                var replyProject = await _projectRepository.GetAsync(ticket.ProjectId);
                if (replyProject?.Settings?.Smtp != null && !string.IsNullOrEmpty(replyProject.Settings.Smtp.Host))
                {
                    message.SendStatus = MessageSendStatus.Pending;
                }
            }

            var created = await _ticketMessageRepository.CreateAsync(message);

            // Send email asynchronously — but only if no attachments are being uploaded
            // If HasPendingAttachments, the frontend will call POST /messages/{id}/send after uploads finish
            if (created.SendStatus == MessageSendStatus.Pending && !commandModel.HasPendingAttachments)
            {
                _ = Task.Run(async () => await SendMessageEmailAsync(ticket, created));
            }

            // If not an internal note, update ticket status to Pending (awaiting customer reply)
            if (!commandModel.IsInternalNote)
            {
                ticket.LastMessageSource = MessageSource.Agent;
                if (ticket.Status == TicketStatus.Open)
                    ticket.Status = TicketStatus.Pending;
                await _ticketRepository.UpdateAsync(ticket);
            }

            _logger.LogInformation("Message added to ticket {TicketId}", id);
            await _auditService.LogAsync(companyId, ticket.ProjectId, commandModel.IsInternalNote ? "NoteAdded" : "ReplySent", "Ticket", id, _appUser);

            // Auto-approve any pending Max draft_reply tasks on this ticket
            // since the agent just sent a reply. Treats the send as approval.
            if (!commandModel.IsInternalNote)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var pendingTasks = await _maxTaskRepository.GetByTicketIdAsync(id);
                        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        foreach (var pt in pendingTasks.Where(t => t.Type == "draft_reply" && t.Status == "pending"))
                        {
                            pt.Status = "approved";
                            pt.ApprovedByUserId = currentUser?.Id;
                            pt.ResolvedOnDateTime = now;
                            await _maxTaskRepository.UpdateAsync(pt);
                        }
                    }
                    catch (Exception ex) { _logger.LogWarning(ex, "Failed to auto-approve Max draft_reply task for ticket {TicketId}", id); }
                });
            }

            return Ok(_mapper.Map<TicketMessageResponse>(created));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding message to ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost("{id}/messages/{messageId}/retry")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketMessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RetryMessage(string companyId, string id, string messageId)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var messages = await _ticketMessageRepository.GetByTicketIdAsync(id);
            var message = messages.FirstOrDefault(m => m.Id == messageId);
            if (message == null) return NotFound();
            if (message.SendStatus != MessageSendStatus.Failed)
                return BadRequest(new BadRequestResponse { Message = "Only failed messages can be retried" });

            message.SendStatus = MessageSendStatus.Pending;
            await _ticketMessageRepository.UpdateAsync(message);

            _ = Task.Run(async () => await SendMessageEmailAsync(ticket, message));

            return Ok(_mapper.Map<TicketMessageResponse>(message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrying message {MessageId}", messageId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    private async Task SendMessageEmailAsync(Ticket ticket, TicketMessage message)
    {
        try
        {
            var project = await _projectRepository.GetAsync(ticket.ProjectId);
            if (project != null)
            {
                var ticketMessages = await _ticketMessageRepository.GetByTicketIdAsync(ticket.Id);
                var lastCustomerMsg = ticketMessages
                    .Where(m => m.Source == MessageSource.Customer && m.Id != message.Id)
                    .OrderByDescending(m => m.CreatedOnDateTime)
                    .FirstOrDefault();

                // Re-read the message to get any attachments added after creation
                var freshMessage = ticketMessages.FirstOrDefault(m => m.Id == message.Id) ?? message;

                List<(string FileName, string ContentType, Stream Content)>? attachmentStreams = null;
                if (freshMessage.Attachments?.Count > 0 && project.Settings?.FileStorage != null)
                {
                    attachmentStreams = new();
                    foreach (var att in freshMessage.Attachments)
                    {
                        var s = await _fileStorageService.DownloadAsync(project.Settings.FileStorage, att.StorageKey);
                        attachmentStreams.Add((att.FileName, att.ContentType, s));
                    }
                }

                var (success, error) = await _emailService.SendReplyAsync(
                    project, ticket, freshMessage, ticket.CustomerEmail!, ticket.CustomerName, lastCustomerMsg, attachmentStreams);

                if (attachmentStreams != null)
                    foreach (var (_, _, s) in attachmentStreams) s.Dispose();

                freshMessage.SendStatus = success ? MessageSendStatus.Sent : MessageSendStatus.Failed;
                freshMessage.SendError = error;
                freshMessage.SentOnDateTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                freshMessage.MessageId = $"{freshMessage.Id}@zipstation";
                await _ticketMessageRepository.UpdateAsync(freshMessage);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Background email send failed for message {MessageId}", message.Id);
            message.SendStatus = MessageSendStatus.Failed;
            message.SendError = ex.Message;
            await _ticketMessageRepository.UpdateAsync(message);
        }
    }

    // What may be uploaded and how big it can be lives in AttachmentPolicy, shared with KanbanBoardController.
    private static readonly TimeSpan AttachmentUrlLifetime = TimeSpan.FromHours(1);

    [HttpPost("{id}/messages/{messageId}/attachments")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketMessageResponse), StatusCodes.Status200OK)]
    [RequestSizeLimit(AttachmentPolicy.MaxRequestSize + 1024)] // allow overhead for multipart headers
    [RequestFormLimits(MultipartBodyLengthLimit = AttachmentPolicy.MaxRequestSize + 1024)]
    public async Task<IActionResult> UploadAttachment(string companyId, string id, string messageId, IFormFile file)
    {
        try
        {
            if (file == null || file.Length == 0)
                return BadRequest(new BadRequestResponse { Message = "No file provided" });
            if (!AttachmentPolicy.IsAllowed(file.ContentType))
                return BadRequest(new BadRequestResponse { Message = AttachmentPolicy.UnsupportedTypeMessage });
            if (file.Length > AttachmentPolicy.MaxSizeFor(file.ContentType))
                return BadRequest(new BadRequestResponse { Message = AttachmentPolicy.SizeLimitMessage(file.ContentType) });

            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanAddMessageAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var project = await _projectRepository.GetAsync(ticket.ProjectId);
            if (project?.Settings?.FileStorage == null || string.IsNullOrEmpty(project.Settings.FileStorage.BucketName))
                return BadRequest(new BadRequestResponse { Message = "File storage not configured for this project" });

            var messages = await _ticketMessageRepository.GetByTicketIdAsync(id);
            var message = messages.FirstOrDefault(m => m.Id == messageId);
            if (message == null) return NotFound();

            var storageKey = $"{companyId}/{ticket.ProjectId}/ticket-attachments/{id}/{messageId}/{MongoDB.Bson.ObjectId.GenerateNewId()}_{SanitizeFileName(file.FileName)}";

            using var stream = file.OpenReadStream();
            await _fileStorageService.UploadAsync(project.Settings.FileStorage, storageKey, stream, file.ContentType);

            var attachment = new MessageAttachment
            {
                FileName = file.FileName,
                ContentType = file.ContentType,
                SizeBytes = file.Length,
                StorageKey = storageKey
            };

            message.Attachments ??= new List<MessageAttachment>();
            message.Attachments.Add(attachment);
            await _ticketMessageRepository.UpdateAsync(message);

            _logger.LogInformation("Attachment {FileName} uploaded to message {MessageId}", file.FileName, messageId);
            var response = _mapper.Map<TicketMessageResponse>(message);
            PopulateAttachmentUrls(new List<TicketMessage> { message }, new List<TicketMessageResponse> { response }, project.Settings.FileStorage);
            return Ok(response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading attachment for message {MessageId}", messageId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost("{id}/messages/{messageId}/send")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketMessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> SendMessage(string companyId, string id, string messageId)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var messages = await _ticketMessageRepository.GetByTicketIdAsync(id);
            var message = messages.FirstOrDefault(m => m.Id == messageId);
            if (message == null) return NotFound();
            if (message.SendStatus != MessageSendStatus.Pending)
                return BadRequest(new BadRequestResponse { Message = "Message is not in pending state" });

            _ = Task.Run(async () => await SendMessageEmailAsync(ticket, message));

            return Ok(_mapper.Map<TicketMessageResponse>(message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error triggering send for message {MessageId}", messageId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpGet("{id}/messages/{messageId}/attachments/{attachmentId}")]
    [MapToApiVersion("1.0")]
    public async Task<IActionResult> DownloadAttachment(string companyId, string id, string messageId, string attachmentId)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanGetTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var project = await _projectRepository.GetAsync(ticket.ProjectId);
            if (project?.Settings?.FileStorage == null)
                return BadRequest(new BadRequestResponse { Message = "File storage not configured" });

            var messages = await _ticketMessageRepository.GetByTicketIdAsync(id);
            var message = messages.FirstOrDefault(m => m.Id == messageId);
            var attachment = message?.Attachments?.FirstOrDefault(a => a.Id == attachmentId);
            if (attachment == null) return NotFound();

            var stream = await _fileStorageService.DownloadAsync(project.Settings.FileStorage, attachment.StorageKey);

            // Stop the browser from re-sniffing a mislabelled body into something executable.
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            return File(stream, attachment.ContentType, attachment.FileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading attachment {AttachmentId}", attachmentId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    /// Stamps a fresh presigned URL onto each attachment in the responses so the SPA can
    /// render images/videos inline directly from S3. Skips silently when storage isn't configured.
    private void PopulateAttachmentUrls(List<TicketMessage> messages, List<TicketMessageResponse> responses, FileStorageSettings? settings)
    {
        if (settings == null || string.IsNullOrEmpty(settings.BucketName)) return;

        var attachmentsById = messages
            .Where(m => m.Attachments != null)
            .SelectMany(m => m.Attachments!)
            .ToDictionary(a => a.Id);

        foreach (var att in responses.Where(r => r.Attachments != null).SelectMany(r => r.Attachments!))
        {
            if (!attachmentsById.TryGetValue(att.Id, out var source)) continue;
            var storageKey = source.StorageKey;
            try
            {
                // Pin Content-Disposition on types a browser would execute if navigated to directly.
                var options = AttachmentPolicy.RequiresForcedDownload(source.ContentType)
                    ? new PresignedUrlOptions { ForceDownload = true, FileName = source.FileName }
                    : null;
                att.Url = _fileStorageService.GeneratePresignedUrl(settings, storageKey, AttachmentUrlLifetime, options);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to generate presigned URL for ticket attachment {StorageKey}", storageKey);
            }
        }
    }

    private static string SanitizeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return "file";
        var name = System.IO.Path.GetFileName(fileName);
        var clean = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_').ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "file" : clean;
    }

    [HttpPost("{id}/link")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> LinkTicket(string companyId, string id, [FromBody] LinkTicketRequest request)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var targetTicket = await ResolveTicketAsync(companyId, request.TargetTicketId);
            if (targetTicket == null)
                return BadRequest(new BadRequestResponse { Message = "Target ticket not found. Enter a ticket number (e.g. 6) or ticket ID." });

            if (ticket.Id == targetTicket.Id)
                return BadRequest(new BadRequestResponse { Message = "Cannot link a ticket to itself" });

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            // Bidirectional link
            if (!ticket.LinkedTicketIds.Contains(targetTicket.Id))
                ticket.LinkedTicketIds.Add(targetTicket.Id);
            if (!targetTicket.LinkedTicketIds.Contains(ticket.Id))
                targetTicket.LinkedTicketIds.Add(ticket.Id);

            await _ticketRepository.UpdateAsync(ticket);
            await _ticketRepository.UpdateAsync(targetTicket);

            await _auditService.LogAsync(companyId, ticket.ProjectId, "Linked", "Ticket", id, _appUser, $"Linked to {request.TargetTicketId}");
            return Ok(_mapper.Map<TicketResponse>(ticket));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error linking ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost("{id}/unlink")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> UnlinkTicket(string companyId, string id, [FromBody] LinkTicketRequest request)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var targetTicket = await ResolveTicketAsync(companyId, request.TargetTicketId);

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            if (targetTicket != null)
            {
                ticket.LinkedTicketIds.Remove(targetTicket.Id);
                await _ticketRepository.UpdateAsync(ticket);

                targetTicket.LinkedTicketIds.Remove(ticket.Id);
                await _ticketRepository.UpdateAsync(targetTicket);
            }
            else
            {
                ticket.LinkedTicketIds.Remove(request.TargetTicketId);
                await _ticketRepository.UpdateAsync(ticket);
            }

            await _auditService.LogAsync(companyId, ticket.ProjectId, "Unlinked", "Ticket", id, _appUser, $"Unlinked from {request.TargetTicketId}");
            return Ok(_mapper.Map<TicketResponse>(ticket));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error unlinking ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost("{id}/merge")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> MergeTicket(string companyId, string id, [FromBody] MergeTicketRequest request)
    {
        try
        {
            var sourceTicket = await _ticketRepository.GetAsync(id);
            if (sourceTicket == null || sourceTicket.CompanyId != companyId) return NotFound();

            var targetTicket = await ResolveTicketAsync(companyId, request.TargetTicketId);
            if (targetTicket == null)
                return BadRequest(new BadRequestResponse { Message = "Target ticket not found. Enter a ticket number (e.g. 6) or ticket ID." });

            if (sourceTicket.Id == targetTicket.Id)
                return BadRequest(new BadRequestResponse { Message = "Cannot merge a ticket into itself" });

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, sourceTicket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            // Move all messages from source to target
            var messages = await _ticketMessageRepository.GetByTicketIdAsync(id);
            foreach (var msg in messages)
            {
                msg.TicketId = targetTicket.Id;
                await _ticketMessageRepository.UpdateAsync(msg);
            }

            // Mark source as merged
            sourceTicket.Status = TicketStatus.Merged;
            sourceTicket.MergedIntoTicketId = targetTicket.Id;
            await _ticketRepository.UpdateAsync(sourceTicket);

            // Add system message to target
            var systemMsg = new TicketMessage
            {
                TicketId = targetTicket.Id,
                CompanyId = companyId,
                ProjectId = targetTicket.ProjectId,
                Body = $"Merged from ticket #{sourceTicket.TicketNumber} ({sourceTicket.Subject}). {messages.Count} messages moved.",
                IsInternalNote = false,
                Source = MessageSource.System
            };
            await _ticketMessageRepository.CreateAsync(systemMsg);

            await _auditService.LogAsync(companyId, sourceTicket.ProjectId, "Merged", "Ticket", id, _appUser, $"Merged into {request.TargetTicketId}");

            // Source ticket is now Merged — cancel any pending Max suggestions for it.
            _ = Task.Run(async () =>
            {
                try { await _maxTaskRepository.SoftDeletePendingByTicketIdAsync(id); }
                catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel Max tasks for merged ticket {TicketId}", id); }
            });

            return Ok(_mapper.Map<TicketResponse>(targetTicket));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error merging ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPatch("{id}/status")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateStatus(string companyId, string id, [FromBody] UpdateTicketStatusRequest request)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            ticket.Status = request.Status;
            var updated = await _ticketRepository.UpdateAsync(ticket);

            var statusUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
            var statusUserName = statusUser?.DisplayName ?? "Someone";
            var systemMsg = new TicketMessage
            {
                TicketId = id,
                CompanyId = companyId,
                ProjectId = ticket.ProjectId,
                Body = $"{statusUserName} changed status to {request.Status}.",
                IsInternalNote = false,
                Source = MessageSource.System
            };
            await _ticketMessageRepository.CreateAsync(systemMsg);

            _logger.LogInformation("Ticket {TicketId} status changed to {Status}", id, request.Status);
            await _auditService.LogAsync(companyId, ticket.ProjectId, "StatusChanged", "Ticket", id, _appUser, $"Status: {request.Status}");

            // Cancel any pending Max suggestions for this ticket once it's no
            // longer actionable. Re-opening doesn't restore them — that's fine,
            // re-enrich button is one click away.
            if (request.Status == TicketStatus.Resolved
                || request.Status == TicketStatus.Closed
                || request.Status == TicketStatus.Merged
                || request.Status == TicketStatus.Abandoned)
            {
                _ = Task.Run(async () =>
                {
                    try { await _maxTaskRepository.SoftDeletePendingByTicketIdAsync(id); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel Max tasks for closed ticket {TicketId}", id); }
                });
            }

            return Ok(_mapper.Map<TicketResponse>(updated));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating ticket status {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPatch("{id}/priority")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePriority(string companyId, string id, [FromBody] UpdateTicketPriorityRequest request)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var oldPriority = ticket.Priority;
            ticket.Priority = request.Priority;
            var updated = await _ticketRepository.UpdateAsync(ticket);

            var priorityUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
            var priorityUserName = priorityUser?.DisplayName ?? "Someone";
            var systemMsg = new TicketMessage
            {
                TicketId = id,
                CompanyId = companyId,
                ProjectId = ticket.ProjectId,
                Body = $"{priorityUserName} changed priority from {oldPriority} to {request.Priority}.",
                IsInternalNote = false,
                Source = MessageSource.System
            };
            await _ticketMessageRepository.CreateAsync(systemMsg);

            await _auditService.LogAsync(companyId, ticket.ProjectId, "PriorityChanged", "Ticket", id, _appUser, $"Priority: {request.Priority}");
            return Ok(_mapper.Map<TicketResponse>(updated));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating ticket priority {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPatch("{id}/assign")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignTicket(string companyId, string id, [FromBody] AssignTicketRequest request)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            ticket.AssignedToUserId = request.UserId;
            var updated = await _ticketRepository.UpdateAsync(ticket);

            _logger.LogInformation("Ticket {TicketId} assigned to {UserId}", id, request.UserId);
            await _auditService.LogAsync(companyId, ticket.ProjectId, "Assigned", "Ticket", id, _appUser, $"Assigned to: {request.UserId ?? "Unassigned"}");
            return Ok(_mapper.Map<TicketResponse>(updated));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error assigning ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPatch("{id}/preserve")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePreserve(string companyId, string id, [FromBody] UpdateTicketPreserveRequest request)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            ticket.IsPreserved = request.IsPreserved;
            var updated = await _ticketRepository.UpdateAsync(ticket);

            var actor = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
            var actorName = actor?.DisplayName ?? "Someone";
            var systemMsg = new TicketMessage
            {
                TicketId = id,
                CompanyId = companyId,
                ProjectId = ticket.ProjectId,
                Body = request.IsPreserved
                    ? $"{actorName} preserved this ticket. It won't be auto-archived for inactivity."
                    : $"{actorName} removed preserve. This ticket will auto-archive after inactivity again.",
                IsInternalNote = false,
                Source = MessageSource.System,
            };
            await _ticketMessageRepository.CreateAsync(systemMsg);

            await _auditService.LogAsync(companyId, ticket.ProjectId, request.IsPreserved ? "Preserved" : "Unpreserved", "Ticket", id, _appUser);
            return Ok(_mapper.Map<TicketResponse>(updated));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating preserve flag for ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPatch("{id}/tags")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(TicketResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateTags(string companyId, string id, [FromBody] UpdateTagsRequest request)
    {
        try
        {
            var ticket = await _ticketRepository.GetAsync(id);
            if (ticket == null || ticket.CompanyId != companyId) return NotFound();

            var gatewayResponse = await _ticketGateway.CanUpdateTicketAsync(companyId, ticket.ProjectId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            ticket.Tags = request.Tags ?? new List<string>();
            var updated = await _ticketRepository.UpdateAsync(ticket);

            _logger.LogInformation("Ticket {TicketId} tags updated", id);
            await _auditService.LogAsync(companyId, ticket.ProjectId, "TagsUpdated", "Ticket", id, _appUser, $"Tags: {string.Join(", ", ticket.Tags)}");
            return Ok(_mapper.Map<TicketResponse>(updated));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating tags for ticket {TicketId}", id);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost("bulk")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(BadRequestResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> BulkAction(string companyId, [FromBody] BulkTicketActionRequest request)
    {
        try
        {
            if (request.TicketIds == null || request.TicketIds.Count == 0)
                return BadRequest(new BadRequestResponse { Message = "No ticket IDs provided" });

            var validActions = new[] { "close", "resolve", "assign", "delete" };
            if (!validActions.Contains(request.Action?.ToLower()))
                return BadRequest(new BadRequestResponse { Message = $"Invalid action. Must be one of: {string.Join(", ", validActions)}" });

            var gatewayResponse = await _ticketGateway.CanListTicketsAsync(companyId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var affectedCount = 0;

            foreach (var ticketId in request.TicketIds)
            {
                var ticket = await _ticketRepository.GetAsync(ticketId);
                if (ticket == null || ticket.CompanyId != companyId)
                    continue;

                switch (request.Action.ToLower())
                {
                    case "close":
                        ticket.Status = TicketStatus.Closed;
                        await _ticketRepository.UpdateAsync(ticket);
                        await _auditService.LogAsync(companyId, ticket.ProjectId, "StatusChanged", "Ticket", ticketId, _appUser, "Status: Closed (bulk)");
                        break;

                    case "resolve":
                        ticket.Status = TicketStatus.Resolved;
                        await _ticketRepository.UpdateAsync(ticket);
                        await _auditService.LogAsync(companyId, ticket.ProjectId, "StatusChanged", "Ticket", ticketId, _appUser, "Status: Resolved (bulk)");
                        break;

                    case "assign":
                        ticket.AssignedToUserId = request.AssignToUserId;
                        await _ticketRepository.UpdateAsync(ticket);
                        await _auditService.LogAsync(companyId, ticket.ProjectId, "Assigned", "Ticket", ticketId, _appUser, $"Assigned to: {request.AssignToUserId ?? "Unassigned"} (bulk)");
                        break;

                    case "delete":
                        ticket.IsVoid = true;
                        await _ticketRepository.UpdateAsync(ticket);
                        await _auditService.LogAsync(companyId, ticket.ProjectId, "Deleted", "Ticket", ticketId, _appUser, "Soft-deleted (bulk)");
                        break;
                }

                affectedCount++;
            }

            _logger.LogInformation("Bulk action '{Action}' performed on {Count} tickets in company {CompanyId}", request.Action, affectedCount, companyId);
            return Ok(new { affectedCount });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error performing bulk action on tickets in company {CompanyId}", companyId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpGet("stats")]
    [MapToApiVersion("1.0")]
    public async Task<IActionResult> GetStats(string companyId, [FromQuery] string? projectId = null)
    {
        try
        {
            var gatewayResponse = await _ticketGateway.CanListTicketsAsync(companyId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            var open = await CountByStatusFilteredAsync(companyId, projectId, TicketStatus.Open);
            var pending = await CountByStatusFilteredAsync(companyId, projectId, TicketStatus.Pending);
            var resolved = await CountByStatusFilteredAsync(companyId, projectId, TicketStatus.Resolved);
            var closed = await CountByStatusFilteredAsync(companyId, projectId, TicketStatus.Closed);

            // Get capacity warnings per project
            var projects = await _projectRepository.GetByCompanyIdAsync(companyId);
            var capacityWarnings = new List<object>();

            foreach (var proj in projects)
            {
                var settings = proj.Settings?.TicketId ?? new TicketIdSettings();
                if (settings.Format == TicketIdFormat.Numeric)
                {
                    var maxCapacity = (long)Math.Pow(10, settings.MaxLength);
                    var currentCount = await _ticketIdCounterRepository.GetCurrentValueAsync(proj.Id);
                    var remaining = maxCapacity - currentCount;
                    var usagePercent = maxCapacity > 0 ? (double)currentCount / maxCapacity * 100 : 0;

                    if (usagePercent >= 80)
                    {
                        capacityWarnings.Add(new
                        {
                            projectId = proj.Id,
                            projectName = proj.Name,
                            currentCount,
                            maxCapacity,
                            remaining,
                            usagePercent = Math.Round(usagePercent, 1)
                        });
                    }
                }
            }

            return Ok(new
            {
                open,
                pending,
                resolved,
                closed,
                total = open + pending + resolved + closed,
                capacityWarnings
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting ticket stats for company {CompanyId}", companyId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpGet("response-times")]
    [MapToApiVersion("1.0")]
    public async Task<IActionResult> GetResponseTimes(string companyId, [FromQuery] string? projectId = null)
    {
        try
        {
            var gatewayResponse = await _ticketGateway.CanListTicketsAsync(companyId);
            if (gatewayResponse.ResponseStatus != GatewayResponseCodes.Ok)
                return ProcessGatewayResponse(gatewayResponse);

            // Get all tickets for the company/project
            var filter = Builders<Ticket>.Filter.Eq(t => t.CompanyId, companyId)
                       & Builders<Ticket>.Filter.Eq(t => t.IsVoid, false);
            if (!string.IsNullOrEmpty(projectId))
                filter &= Builders<Ticket>.Filter.Eq(t => t.ProjectId, projectId);

            var tickets = await _ticketRepository.GetCollection().Find(filter)
                .SortByDescending(t => t.CreatedOnDateTime)
                .Limit(100) // Last 100 tickets for performance
                .ToListAsync();

            // Calculate average response time per agent
            var agentStats = new Dictionary<string, (int count, double totalMinutes, string name)>();
            var responseTimes = new List<double>();

            foreach (var ticket in tickets)
            {
                if (string.IsNullOrEmpty(ticket.AssignedToUserId)) continue;

                var messages = await _ticketMessageRepository.GetByTicketIdAsync(ticket.Id);
                var customerMsg = messages.FirstOrDefault(m => m.Source == MessageSource.Customer);
                var agentMsg = messages.FirstOrDefault(m => m.Source == MessageSource.Agent && m.CreatedOnDateTime > (customerMsg?.CreatedOnDateTime ?? 0));

                if (customerMsg != null && agentMsg != null)
                {
                    var responseMinutes = (agentMsg.CreatedOnDateTime - customerMsg.CreatedOnDateTime) / 60000.0;
                    responseTimes.Add(responseMinutes);

                    var agentId = ticket.AssignedToUserId;
                    if (!agentStats.ContainsKey(agentId))
                        agentStats[agentId] = (0, 0, "");
                    var (count, total, name) = agentStats[agentId];
                    agentStats[agentId] = (count + 1, total + responseMinutes, agentMsg.AuthorName ?? agentId);
                }
            }

            var avgResponseMinutes = responseTimes.Count > 0 ? responseTimes.Average() : 0;
            var medianResponseMinutes = responseTimes.Count > 0
                ? responseTimes.OrderBy(x => x).ElementAt(responseTimes.Count / 2)
                : 0;

            var agents = agentStats.Select(kvp => new {
                agentId = kvp.Key,
                agentName = kvp.Value.name,
                ticketsHandled = kvp.Value.count,
                avgResponseMinutes = kvp.Value.count > 0 ? Math.Round(kvp.Value.totalMinutes / kvp.Value.count, 1) : 0
            }).OrderBy(a => a.avgResponseMinutes).ToList();

            return Ok(new {
                avgResponseMinutes = Math.Round(avgResponseMinutes, 1),
                medianResponseMinutes = Math.Round(medianResponseMinutes, 1),
                totalTicketsAnalyzed = tickets.Count,
                totalWithResponses = responseTimes.Count,
                agents
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error computing response times for company {CompanyId}", companyId);
            return StatusCode(500, new BadRequestResponse { Message = "An unexpected error occurred" });
        }
    }

    [HttpPost("{id}/heartbeat")]
    [MapToApiVersion("1.0")]
    public async Task<IActionResult> Heartbeat(string companyId, string id)
    {
        var currentUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
        if (currentUser == null) return Unauthorized();

        var collection = _database.GetCollection<TicketViewer>("ticketViewers");
        var filter = Builders<TicketViewer>.Filter.Eq(v => v.TicketId, id)
                   & Builders<TicketViewer>.Filter.Eq(v => v.UserId, currentUser.Id);

        var update = Builders<TicketViewer>.Update
            .Set(v => v.LastHeartbeat, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            .Set(v => v.UserDisplayName, currentUser.DisplayName)
            .Set(v => v.AvatarUrl, currentUser.AvatarUrl)
            .SetOnInsert(v => v.Id, MongoDB.Bson.ObjectId.GenerateNewId().ToString())
            .SetOnInsert(v => v.TicketId, id)
            .SetOnInsert(v => v.UserId, currentUser.Id);

        await collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true });

        // Return current viewers (active in last 60 seconds, excluding self)
        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-60).ToUnixTimeMilliseconds();
        var viewers = await collection
            .Find(Builders<TicketViewer>.Filter.Eq(v => v.TicketId, id)
                & Builders<TicketViewer>.Filter.Gt(v => v.LastHeartbeat, cutoff)
                & Builders<TicketViewer>.Filter.Ne(v => v.UserId, currentUser.Id))
            .ToListAsync();

        return Ok(viewers.Select(v => new { v.UserId, v.UserDisplayName, v.AvatarUrl }));
    }

    private async Task<long> CountByStatusFilteredAsync(string companyId, string? projectId, TicketStatus status)
    {
        if (string.IsNullOrEmpty(projectId))
            return await _ticketRepository.CountByStatusAsync(companyId, status);

        var filter = Builders<Ticket>.Filter.Eq(t => t.CompanyId, companyId)
                   & Builders<Ticket>.Filter.Eq(t => t.ProjectId, projectId)
                   & Builders<Ticket>.Filter.Eq(t => t.Status, status)
                   & Builders<Ticket>.Filter.Eq(t => t.IsVoid, false);
        return await _ticketRepository.GetCollection().CountDocumentsAsync(filter);
    }

    private async Task<Ticket?> ResolveTicketAsync(string companyId, string targetIdOrNumber)
    {
        // Try by MongoDB ID first
        var ticket = await _ticketRepository.GetAsync(targetIdOrNumber);
        if (ticket != null && ticket.CompanyId == companyId) return ticket;

        // Try by ticket number (strip leading zeros, parse as number)
        if (long.TryParse(targetIdOrNumber.TrimStart('0'), out var ticketNum) && ticketNum > 0)
        {
            ticket = await _ticketRepository.GetByTicketNumberAsync(companyId, ticketNum);
            if (ticket != null) return ticket;
        }

        return null;
    }

    private async Task<long> GenerateTicketNumberAsync(string projectId, TicketIdSettings settings)
    {
        if (!settings.UseRandomNumbers)
        {
            var next = await _ticketIdCounterRepository.GetNextTicketNumberAsync(projectId);
            return Math.Max(next, settings.StartingNumber > 0 ? settings.StartingNumber : next);
        }

        // Random number generation within the configured range
        var min = settings.StartingNumber > 0 ? settings.StartingNumber : (long)Math.Pow(10, Math.Max(settings.MinLength, 3) - 1);
        var max = (long)Math.Pow(10, settings.MaxLength) - 1;
        if (min > max) min = max / 2;

        var random = new Random();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var candidate = (long)(random.NextDouble() * (max - min + 1)) + min;
            var exists = await _ticketRepository.ExistsByTicketNumberAndProjectAsync(projectId, candidate);
            if (!exists) return candidate;
        }

        // Fallback: use sequential if random fails after 100 attempts
        return await _ticketIdCounterRepository.GetNextTicketNumberAsync(projectId);
    }

    private static string GenerateDisplayId(long ticketNumber, TicketIdSettings settings)
    {
        var prefix = settings.Prefix ?? "";
        var minLen = Math.Max(settings.MinLength, 3);

        string idPart;
        switch (settings.Format)
        {
            case TicketIdFormat.Alphanumeric:
                idPart = ToAlphanumeric(ticketNumber).PadLeft(minLen, '0');
                break;

            case TicketIdFormat.DateNumeric:
                var datePart = DateTime.UtcNow.ToString("yyMMdd");
                var numPart = ticketNumber.ToString().PadLeft(Math.Max(minLen - 6, 2), '0');
                idPart = $"{datePart}-{numPart}";
                break;

            default: // Numeric
                idPart = ticketNumber.ToString().PadLeft(minLen, '0');
                break;
        }

        return string.IsNullOrEmpty(prefix) ? idPart : $"{prefix}-{idPart}";
    }

    [HttpGet("{id}/draft")]
    [MapToApiVersion("1.0")]
    public async Task<IActionResult> GetDraft(string companyId, string id)
    {
        var currentUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
        if (currentUser == null) return Unauthorized();

        var draft = await _ticketDraftRepository.GetByTicketAndUserAsync(id, currentUser.Id);
        if (draft == null) return Ok(new { exists = false });

        return Ok(new { exists = true, body = draft.Body, bodyHtml = draft.BodyHtml, isInternalNote = draft.IsInternalNote, isAiDraft = draft.IsAiDraft });
    }

    [HttpPut("{id}/draft")]
    [MapToApiVersion("1.0")]
    public async Task<IActionResult> SaveDraft(string companyId, string id, [FromBody] SaveDraftRequest request)
    {
        var currentUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
        if (currentUser == null) return Unauthorized();

        var draft = await _ticketDraftRepository.GetByTicketAndUserAsync(id, currentUser.Id);
        if (draft == null)
        {
            draft = new TicketDraft
            {
                TicketId = id,
                UserId = currentUser.Id,
                Body = request.Body,
                BodyHtml = request.BodyHtml,
                IsInternalNote = request.IsInternalNote,
                IsAiDraft = request.IsAiDraft
            };
            await _ticketDraftRepository.CreateAsync(draft);
        }
        else
        {
            draft.Body = request.Body;
            draft.BodyHtml = request.BodyHtml;
            draft.IsInternalNote = request.IsInternalNote;
            draft.IsAiDraft = request.IsAiDraft;
            await _ticketDraftRepository.UpdateAsync(draft);
        }

        return Ok();
    }

    [HttpDelete("{id}/draft")]
    [MapToApiVersion("1.0")]
    public async Task<IActionResult> DeleteDraft(string companyId, string id)
    {
        var currentUser = await _userRepository.GetByFirebaseUserIdAsync(_appUser.UserId!);
        if (currentUser == null) return Unauthorized();

        var draft = await _ticketDraftRepository.GetByTicketAndUserAsync(id, currentUser.Id);
        if (draft != null)
            await _ticketDraftRepository.RemoveAsync(draft.Id);

        return Ok();
    }

    private static string ToAlphanumeric(long number)
    {
        const string chars = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ"; // no I, O (ambiguous)
        if (number == 0) return "0";

        var result = "";
        while (number > 0)
        {
            result = chars[(int)(number % chars.Length)] + result;
            number /= chars.Length;
        }
        return result;
    }
}

public class CreateTicketRequest
{
    public string ProjectId { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public TicketPriority Priority { get; set; } = TicketPriority.Normal;
    public string? CustomerName { get; set; }
    public string? CustomerEmail { get; set; }
    public List<string>? Tags { get; set; }
    public string? Body { get; set; }
    public string? BodyHtml { get; set; }
}

public class UpdateTicketStatusRequest
{
    public TicketStatus Status { get; set; }
}

public class LinkTicketRequest
{
    public string TargetTicketId { get; set; } = string.Empty;
}

public class MergeTicketRequest
{
    public string TargetTicketId { get; set; } = string.Empty;
}

public class AssignTicketRequest
{
    public string? UserId { get; set; }
}

public class SaveDraftRequest
{
    public string Body { get; set; } = string.Empty;
    public string? BodyHtml { get; set; }
    public bool IsInternalNote { get; set; }
    public bool IsAiDraft { get; set; }
}

public class UpdateTagsRequest
{
    public List<string> Tags { get; set; } = new();
}

public class UpdateTicketPreserveRequest
{
    public bool IsPreserved { get; set; }
}

public class UpdateTicketPriorityRequest
{
    public TicketPriority Priority { get; set; }
}

public class BulkTicketActionRequest
{
    public List<string> TicketIds { get; set; } = new();
    public string Action { get; set; } = string.Empty; // "close", "resolve", "assign", "delete"
    public string? AssignToUserId { get; set; }
}
