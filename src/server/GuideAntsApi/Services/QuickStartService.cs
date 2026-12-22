using GuideAntsApi.DataModel;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Core;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Conversations;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Endpoints;

namespace GuideAntsApi.Services;

public interface IQuickStartService
{
    Task<QuickStartResultDto> CreateQuickStartProjectAsync();
}

public class QuickStartService : IQuickStartService
{
    private readonly IProjectService _projectService;
    private readonly INotebookService _notebookService;
    private readonly IConversationService _conversationService;
    private readonly INotebookTemplateService _templateService;
    private readonly ApplicationDbContext _context;
    private readonly ITeamAccessService? _teamAccessService;
    private readonly ICurrentUserService? _currentUserService;

    public QuickStartService(
        IProjectService projectService,
        INotebookService notebookService,
        IConversationService conversationService,
        INotebookTemplateService templateService,
        ApplicationDbContext context,
        ITeamAccessService? teamAccessService = null,
        ICurrentUserService? currentUserService = null)
    {
        _projectService = projectService;
        _notebookService = notebookService;
        _conversationService = conversationService;
        _templateService = templateService;
        _context = context;
        _teamAccessService = teamAccessService;
        _currentUserService = currentUserService;
    }

    public async Task<QuickStartResultDto> CreateQuickStartProjectAsync()
    {
        // Resolve the caller so the quick-start project can be created inside
        // one of the caller's teams (D4). When no access services are wired
        // (unit tests), fall back to the historical no-team behaviour.
        var userId = Guid.Empty;
        var userName = "User";
        Guid? teamId = null;
        if (_teamAccessService is not null && _currentUserService is not null)
        {
            var currentUser = await _currentUserService.GetCurrentUserAsync().ConfigureAwait(false);
            if (currentUser is null)
            {
                throw new NotFoundException("The current user was not found.");
            }

            userId = currentUser.UserId;
            userName = currentUser.Name;
            var teams = await _teamAccessService.GetCurrentUserTeamsAsync().ConfigureAwait(false);
            if (teams.Count == 0)
            {
                throw new NotFoundException("The current user does not belong to a team.");
            }

            teamId = teams[0].Id;
        }

        // Create project
        var projectDto = new CreateProjectDto(
            Title: $"{userName}'s Quick Start Project",
            Description: "A starter project to help you learn ways to use GuideAnts Notebooks",
            TeamId: teamId
        );

        var project = await _projectService.CreateProjectAsync(projectDto);

        // Get Creative Guide template for this user
        var templates = await _templateService.GetTemplatesAsync(project.Id, userId);
        var creativeGuideTemplate = templates.FirstOrDefault(t => t.TemplateName == "Creative Guide");
        if (creativeGuideTemplate == null)
        {
            throw new InvalidOperationException("Creative Guide template not found");
        }

        // Create notebook with Creative Guide
        var notebookDto = new CreateNotebookDto
        {
            Title = "Getting Started",
            Description = "Your first notebook to explore GuideAnts capabilities",
            GuideId = creativeGuideTemplate.Id
        };

        var notebook = await _notebookService.CreateAsync(project.Id, notebookDto);

        // Create conversation
        var conversation = await _conversationService.CreateConversationAsync(notebook.Id, "New Conversation");

        return new QuickStartResultDto(
            ProjectId: project.Id,
            ProjectTitle: project.Title,
            NotebookId: notebook.Id,
            NotebookTitle: notebook.Title,
            ConversationId: conversation.Id,
            ConversationTitle: conversation.Title
        );
    }
}
