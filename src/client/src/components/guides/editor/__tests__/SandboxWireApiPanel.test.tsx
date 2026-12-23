import { describe, expect, it, vi, beforeEach } from 'vitest';
import userEvent from '@testing-library/user-event';
import { render, screen, waitFor } from '../../../../test/test-utils';
import { SandboxWireApiPanel } from '../SandboxWireApiPanel';
import { api } from '../../../../services/api';

vi.mock('../../../../services/api', () => ({
  api: {
    projects: {
      notebookTemplates: {
        getAssistants: vi.fn(),
      },
    },
    guides: {
      catalogs: {
        globalAssistants: vi.fn(),
      },
      guides: {
        getProjectPublishedApi: vi.fn(),
      },
    },
    teamGuides: {
      assistants: {
        list: vi.fn(),
      },
    },
  },
}));

describe('SandboxWireApiPanel', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(api.guides.guides.getProjectPublishedApi).mockResolvedValue(null);
  });

  it('loads crew assistants for a guide and patches config when enabled', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const onDirtyChange = vi.fn();

    vi.mocked(api.projects.notebookTemplates.getAssistants).mockResolvedValue([
      { id: 'guide-1', name: 'Owner' },
      { id: 'crew-1', name: 'Researcher' },
    ]);

    render(
      <SandboxWireApiPanel
        projectId="project-1"
        guideId="guide-1"
        crewMemberIds={[]}
        config={{ enabled: false }}
        onChange={onChange}
        onDirtyChange={onDirtyChange}
      />,
    );

    await waitFor(() => {
      expect(api.projects.notebookTemplates.getAssistants).toHaveBeenCalledWith('guide-1', 'project-1');
    });

    await user.click(screen.getByRole('checkbox'));
    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({ enabled: true }));
    expect(onDirtyChange).toHaveBeenCalled();
  });

  it('uses global assistants filtered by crew ids when no guide id is provided', async () => {
    vi.mocked(api.guides.catalogs.globalAssistants).mockResolvedValue([
      { id: 'crew-1', name: 'Analyst' },
      { id: 'crew-2', name: 'Writer' },
    ]);

    render(
      <SandboxWireApiPanel
        projectId="project-1"
        crewMemberIds={['crew-2']}
        config={{ enabled: true, targetAssistantId: 'crew-2' }}
        onChange={vi.fn()}
      />,
    );

    await waitFor(() => {
      expect(screen.getByRole('option', { name: 'Writer' })).toBeInTheDocument();
    });
    expect(screen.queryByRole('option', { name: 'Analyst' })).not.toBeInTheDocument();
  });

  it('shows warning when no target assistants are available', async () => {
    vi.mocked(api.projects.notebookTemplates.getAssistants).mockResolvedValue([
      { id: 'guide-1', name: 'Owner only' },
    ]);

    render(
      <SandboxWireApiPanel
        projectId="project-1"
        guideId="guide-1"
        crewMemberIds={[]}
        config={{ enabled: true }}
        onChange={vi.fn()}
      />,
    );

    expect(
      await screen.findByText(/Add crew members to this guide/i),
    ).toBeInTheDocument();
  });

  it('hides the target mode selector when the project has no published API', async () => {
    vi.mocked(api.projects.notebookTemplates.getAssistants).mockResolvedValue([
      { id: 'crew-1', name: 'Researcher' },
    ]);

    render(
      <SandboxWireApiPanel
        projectId="project-1"
        guideId="guide-1"
        crewMemberIds={[]}
        config={{ enabled: true, targetAssistantId: 'crew-1' }}
        onChange={vi.fn()}
      />,
    );

    await waitFor(() => {
      expect(api.guides.guides.getProjectPublishedApi).toHaveBeenCalledWith('project-1');
    });
    expect(screen.queryByText("This project's published API")).not.toBeInTheDocument();
    expect(screen.getByLabelText('Target assistant')).toBeInTheDocument();
  });

  it('offers project API mode when the project has a published API', async () => {
    vi.mocked(api.projects.notebookTemplates.getAssistants).mockResolvedValue([
      { id: 'crew-1', name: 'Researcher' },
    ]);
    vi.mocked(api.guides.guides.getProjectPublishedApi).mockResolvedValue({
      projectId: 'project-1',
      active: true,
      hasApiKey: true,
      models: [],
    } as never);

    render(
      <SandboxWireApiPanel
        projectId="project-1"
        guideId="guide-1"
        crewMemberIds={[]}
        config={{ enabled: true, targetAssistantId: 'crew-1' }}
        onChange={vi.fn()}
      />,
    );

    const projectRadio = await screen.findByRole('radio', { name: "This project's published API" });
    expect(projectRadio).toBeInTheDocument();
    expect(screen.getByLabelText('Target assistant')).toBeInTheDocument();
  });

  it('selecting project API mode clears the assistant target and hides the selector', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    vi.mocked(api.projects.notebookTemplates.getAssistants).mockResolvedValue([
      { id: 'crew-1', name: 'Researcher' },
    ]);
    vi.mocked(api.guides.guides.getProjectPublishedApi).mockResolvedValue({
      projectId: 'project-1',
      active: true,
      hasApiKey: true,
      models: [],
    } as never);

    render(
      <SandboxWireApiPanel
        projectId="project-1"
        guideId="guide-1"
        crewMemberIds={[]}
        config={{ enabled: true, targetAssistantId: 'crew-1' }}
        onChange={onChange}
      />,
    );

    const projectRadio = await screen.findByRole('radio', { name: "This project's published API" });
    await user.click(projectRadio);

    expect(onChange).toHaveBeenLastCalledWith(
      expect.objectContaining({ targetMode: 'projectApi', targetAssistantId: undefined }),
    );
  });

  it('renders project mode for a saved projectApi config without an assistant selector', async () => {
    vi.mocked(api.projects.notebookTemplates.getAssistants).mockResolvedValue([
      { id: 'crew-1', name: 'Researcher' },
    ]);
    vi.mocked(api.guides.guides.getProjectPublishedApi).mockResolvedValue({
      projectId: 'project-1',
      active: true,
      hasApiKey: true,
      models: [],
    } as never);

    render(
      <SandboxWireApiPanel
        projectId="project-1"
        guideId="guide-1"
        crewMemberIds={[]}
        config={{ enabled: true, targetMode: 'projectApi' }}
        onChange={vi.fn()}
      />,
    );

    const projectRadio = await screen.findByRole('radio', { name: "This project's published API" });
    expect(projectRadio).toBeChecked();
    expect(screen.queryByLabelText('Target assistant')).not.toBeInTheDocument();
  });
  it('loads crew assistants in team context from team + global catalogs', async () => {
    vi.mocked(api.teamGuides.assistants.list).mockResolvedValue([
      { id: 'crew-1', name: 'Researcher' },
      { id: 'guide-1', name: 'Owner' },
    ]);
    vi.mocked(api.guides.catalogs.globalAssistants).mockResolvedValue([
      { id: 'crew-2', name: 'Writer' },
      { id: 'crew-3', name: 'Not in crew' },
    ]);

    render(
      <SandboxWireApiPanel
        teamId="team-1"
        guideId="guide-1"
        crewMemberIds={['crew-1', 'crew-2']}
        config={{ enabled: true }}
        onChange={vi.fn()}
      />,
    );

    await waitFor(() => {
      expect(api.teamGuides.assistants.list).toHaveBeenCalledWith('team-1');
      expect(screen.getByRole('option', { name: 'Researcher' })).toBeInTheDocument();
      expect(screen.getByRole('option', { name: 'Writer' })).toBeInTheDocument();
    });
    expect(screen.queryByRole('option', { name: 'Owner' })).not.toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Not in crew' })).not.toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: "This project's published API" })).not.toBeInTheDocument();
    expect(api.projects.notebookTemplates.getAssistants).not.toHaveBeenCalled();
  });
});
