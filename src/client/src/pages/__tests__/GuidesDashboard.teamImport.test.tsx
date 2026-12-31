import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, waitFor, fireEvent } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import GuidesDashboard from '../GuidesDashboard';
import { api } from '../../services/api';

vi.mock('../../services/api');
vi.mock('../../tour/useRegisterTour', () => ({ useRegisterTour: vi.fn() }));

const toastMock = vi.hoisted(() => ({ showToast: vi.fn(), removeToast: vi.fn() }));
vi.mock('../../components/common/Toast', () => ({ useToast: () => toastMock }));

vi.mock('../../contexts/ProjectContext', () => ({
  ProjectProvider: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
  useProject: () => ({
    project: { id: 'p1', name: 'Project', notebooks: [] },
    error: null,
    isLoading: false,
    selectedItem: null,
    expandedSections: {},
    setSelectedItem: vi.fn(),
    toggleSection: vi.fn(),
    isOwner: () => true,
    renameFile: vi.fn(),
  }),
}));
vi.mock('../../hooks/useProjectFilesPolling', () => ({
  useProjectFilesPolling: () => ({ folderTree: null, refresh: vi.fn() }),
}));
vi.mock('../../hooks/useProjectNotebooksPolling', () => ({
  useProjectNotebooksPolling: () => ({ notebooks: [], refresh: vi.fn() }),
}));
vi.mock('../../hooks/useFolderOperations', () => ({
  useFolderOperations: () => ({
    createFolder: vi.fn(),
    updateFolder: vi.fn(),
    deleteFolder: vi.fn(),
    moveFile: vi.fn(),
    uploadFiles: vi.fn(),
  }),
}));
vi.mock('../../components/layouts/ProjectLayout', () => ({
  ProjectLayout: ({ content }: { content: React.ReactNode }) => <div data-testid="layout">{content}</div>,
}));
vi.mock('../../components/layouts/SidebarContainer', () => ({
  SidebarContainer: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));
vi.mock('../../components/project/sidebar/ProjectSidebar', () => ({ ProjectSidebar: () => null }));
vi.mock('../../components/guides/skillStore/SkillStoreTab', () => ({ SkillStoreTab: () => null }));
vi.mock('../../components/guides/apiEndpoints/ProjectApiEndpointsTab', () => ({
  ProjectApiEndpointsTab: () => null,
}));

const TEAM_ID = 't1';
const PROJECT_ID = 'p9';

const ownerTeam = { teamId: TEAM_ID, teamRole: 'Owner', name: 'Team One' };
const mergedGuide = { id: 'g1', name: 'Imported Guide', description: 'd', avatarUrl: null, ownerTeamId: TEAM_ID };
const imported = { id: 'g2', name: 'Fresh Guide', warnings: [] };

/**
 * The header handler creates a detached <input type=file>, wires onchange, and calls
 * .click(). Capture the input at creation time, then fire its onchange with the chosen file.
 */
async function clickImportWithFile(buttonName: RegExp | string, file: File) {
  let captured: HTMLInputElement | null = null;
  const realCreate = document.createElement.bind(document);
  const createSpy = vi.spyOn(document, 'createElement').mockImplementation(((tag: string) => {
    if (tag === 'input') {
      const el = realCreate('input');
      captured = el as unknown as HTMLInputElement;
      el.click = vi.fn();
      return el as unknown as HTMLElement;
    }
    return realCreate(tag as keyof Document) as unknown as HTMLElement;
  }) as unknown as typeof document.createElement);
  fireEvent.click(screen.getByRole('button', { name: buttonName }));
  createSpy.mockRestore();
  expect(captured).not.toBeNull();
  Object.defineProperty(captured!, 'files', { value: [file], configurable: true });
  fireEvent.change(captured!);
}

const renderTeamDashboard = () =>
  render(
    <MemoryRouter initialEntries={[`/teams/${TEAM_ID}/guides`]}>
      <Routes>
        <Route path="/teams/:teamId/guides" element={<GuidesDashboard />} />
      </Routes>
    </MemoryRouter>
  );

describe('GuidesDashboard team surface import', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.teams.me).mockResolvedValue([ownerTeam] as never);
    vi.mocked(api.teamGuides.guides.listMerged).mockResolvedValue([mergedGuide] as never);
    vi.mocked(api.teamGuides.assistants.listMerged).mockResolvedValue([]);
    vi.mocked(api.projects.getUserProjects).mockResolvedValue([{ id: PROJECT_ID, title: 'Team Project', teamId: TEAM_ID }] as never);
    vi.mocked(api.projects.getUserProjects).mockResolvedValue([{ id: PROJECT_ID, title: 'Team Project', teamId: TEAM_ID }] as never);
    vi.mocked(api.teamGuides.guides.getPublishedInProject).mockResolvedValue(null as never);
    vi.mocked(api.guides.guides.getPublishedInProject).mockResolvedValue(null as never);
  });

  it('renders Import buttons for guides and assistants tabs on the team route', async () => {
    renderTeamDashboard();
    await waitFor(() => expect(api.teams.me).toHaveBeenCalled());
    await waitFor(() => expect(screen.getByRole('button', { name: /import/i })).toBeInTheDocument());
    expect(screen.getByRole('button', { name: /create guide/i })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /assistants/i }));
    await waitFor(() => expect(screen.getByRole('button', { name: /import/i })).toBeInTheDocument());
    expect(screen.getByRole('button', { name: /create assistant/i })).toBeInTheDocument();
  });

  it('imports a guide through the team endpoint and reloads the merged list', async () => {
    renderTeamDashboard();
    await waitFor(() => expect(screen.getByRole('button', { name: /import/i })).toBeInTheDocument());

    const file = new File(['zip'], 'guide.zip', { type: 'application/zip' });
    vi.mocked(api.teamGuides.guides.import).mockResolvedValue(imported as never);
    vi.mocked(api.teamGuides.guides.listMerged).mockResolvedValue([mergedGuide, { ...imported, ownerTeamId: TEAM_ID }] as never);

    await clickImportWithFile(/import/i, file);

    await waitFor(() =>
      expect(api.teamGuides.guides.import).toHaveBeenCalledWith(TEAM_ID, file)
    );
    await waitFor(() =>
      expect(api.teamGuides.guides.listMerged).toHaveBeenCalledTimes(2)
    );
    expect(toastMock.showToast).toHaveBeenCalledWith(
      expect.objectContaining({ type: 'success', title: 'Guide imported successfully' })
    );
  });

  it('imports an assistant through the team endpoint and reloads the merged list', async () => {
    renderTeamDashboard();
    await waitFor(() => expect(screen.getByRole('button', { name: /import/i })).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /assistants/i }));
    await waitFor(() => expect(screen.getByRole('button', { name: /import/i })).toBeInTheDocument());

    const file = new File(['zip'], 'assistant.zip', { type: 'application/zip' });
    vi.mocked(api.teamGuides.assistants.import).mockResolvedValue({ id: 'a2', warnings: [] } as never);

    await clickImportWithFile(/import/i, file);

    await waitFor(() =>
      expect(api.teamGuides.assistants.import).toHaveBeenCalledWith(TEAM_ID, file)
    );
    await waitFor(() =>
      expect(api.teamGuides.assistants.listMerged).toHaveBeenCalledTimes(2)
    );
    expect(toastMock.showToast).toHaveBeenCalledWith(
      expect.objectContaining({ type: 'success', title: 'Assistant imported successfully' })
    );
  });

  it('surfaces an import failure as an error toast', async () => {
    renderTeamDashboard();
    await waitFor(() => expect(screen.getByRole('button', { name: /import/i })).toBeInTheDocument());

    vi.mocked(api.teamGuides.guides.import).mockRejectedValue(new Error('File must be a .zip archive') as never);
    await clickImportWithFile(/import/i, new File(['x'], 'guide.zip'));

    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: 'Failed to import guide', message: 'File must be a .zip archive' })
      )
    );
  });
});
