import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import GuidesDashboard from '../GuidesDashboard';
import { api } from '../../services/api';
import { resetLoadErrorKeysForTests } from '../../features/notifications/errorToasts';

vi.mock('../../services/api');
vi.mock('../../tour/useRegisterTour', () => ({ useRegisterTour: vi.fn() }));

const toastMock = vi.hoisted(() => ({ showToast: vi.fn(), removeToast: vi.fn() }));
vi.mock('../../components/common/Toast', () => ({ useToast: () => toastMock }));

vi.mock('../../contexts/ProjectContext', () => ({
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
  ProjectLayout: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));
vi.mock('../../components/layouts/SidebarContainer', () => ({
  SidebarContainer: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));
vi.mock('../../components/project/sidebar/ProjectSidebar', () => ({ ProjectSidebar: () => null }));
vi.mock('../../components/guides/skillStore/SkillStoreTab', () => ({ SkillStoreTab: () => null }));
vi.mock('../../components/guides/apiEndpoints/ProjectApiEndpointsTab', () => ({
  ProjectApiEndpointsTab: () => null,
}));

const guide = { id: 'g1', name: 'Guide One', description: 'd', avatarUrl: null };

const renderDashboard = () =>
  render(
    <MemoryRouter initialEntries={['/projects/p1/guides']}>
      <Routes>
        <Route path="/projects/:projectId/guides" element={<GuidesDashboard />} />
      </Routes>
    </MemoryRouter>
  );

describe('GuidesDashboard load errors', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetLoadErrorKeysForTests();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.guides.projectGuides.list).mockResolvedValue([guide] as never);
    vi.mocked(api.guides.projectGuides.listAssistants).mockResolvedValue([]);
  });

  it('shows one toast when publish status fails to load for several guides', async () => {
    vi.mocked(api.guides.projectGuides.list).mockResolvedValue([guide, { ...guide, id: 'g2', name: 'Guide Two' }] as never);
    vi.mocked(api.guides.guides.getPublishedInProject).mockRejectedValue(new Error('status down'));
    renderDashboard();
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load publish status", message: 'status down' })
      )
    );
    await waitFor(() => expect(api.guides.guides.getPublishedInProject).toHaveBeenCalledTimes(2));
    const statusToasts = toastMock.showToast.mock.calls.filter(([t]) => t.title === "Couldn't load publish status");
    expect(statusToasts).toHaveLength(1);
  });

  it('shows a toast once when loading published guides throws', async () => {
    vi.mocked(api.guides.guides.getPublishedInProject).mockImplementation(() => {
      throw new Error('published down');
    });
    const first = renderDashboard();
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load published guides", message: 'published down' })
      )
    );
    first.unmount();
    renderDashboard();
    await waitFor(() => expect(api.guides.guides.getPublishedInProject).toHaveBeenCalledTimes(2));
    const toasts = toastMock.showToast.mock.calls.filter(([t]) => t.title === "Couldn't load published guides");
    expect(toasts).toHaveLength(1);
  });
});
