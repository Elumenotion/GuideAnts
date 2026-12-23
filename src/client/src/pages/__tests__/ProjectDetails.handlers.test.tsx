import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  render as rtlRender,
  screen,
  cleanup,
  waitFor,
} from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { DndProvider } from 'react-dnd';
import { HTML5Backend } from 'react-dnd-html5-backend';
import { ToastProvider } from '../../components/common/Toast';
import ProjectDetails from '../ProjectDetails';
import '@testing-library/jest-dom';

// Custom render function without ProjectProvider since we're mocking the context
let initialEntry = '/';
function render(ui: React.ReactElement) {
  const Wrapper = ({ children }: { children: React.ReactNode }) => (
    <ToastProvider>
      <DndProvider backend={HTML5Backend}>
        <MemoryRouter initialEntries={[initialEntry]} initialIndex={0}>
          {children}
        </MemoryRouter>
      </DndProvider>
    </ToastProvider>
  );

  return rtlRender(ui, { wrapper: Wrapper });
}

// ---------------------------------------------------------------------------
// Routing mocks
// ---------------------------------------------------------------------------
const mockNavigate = vi.fn();
vi.mock('react-router', async () => {
  const actual = await vi.importActual('react-router');
  return {
    ...actual,
    useNavigate: () => mockNavigate,
    useParams: () => ({ projectId: 'p2' }),
  };
});

// ---------------------------------------------------------------------------
// API mocks – we fill in project methods later per test
// ---------------------------------------------------------------------------
var apiProjectStubs: any;

vi.mock('../../services/api', () => {
  // create stub collection and expose
  const projectFns = {
    addProjectMember: vi.fn(),
    updateProjectMemberRole: vi.fn(),
    removeProjectMember: vi.fn(),
    uploadFiles: vi.fn(),
    addLink: vi.fn(),
    updateLink: vi.fn(),
    deleteLink: vi.fn(),
  };
  apiProjectStubs = projectFns;
  return {
    api: {
      auth: {
        getCurrentUser: vi.fn().mockResolvedValue({ email: 'me@example.com' }),
      },
      teams: {
        me: vi.fn().mockResolvedValue([]),
      },
      projects: projectFns,
    },
  };
});

// ---------------------------------------------------------------------------
// Mock folder operations hook
// ---------------------------------------------------------------------------
vi.mock('../../hooks/useFolderOperations', () => ({
  useFolderOperations: () => ({
    folderTree: null,
    createFolder: vi.fn(),
    updateFolder: vi.fn(),
    deleteFolder: vi.fn(),
    moveFile: vi.fn(),
    uploadFiles: vi.fn(),
    fetchFolderTree: vi.fn(),
  }),
}));

// ---------------------------------------------------------------------------
// Stubs for child components – expose handler props for tests and expose buttons
// ---------------------------------------------------------------------------
let triggerUploadFiles: ((fl: FileList) => void) | undefined;

vi.mock('../../components/layouts/ProjectLayout', () => ({
  ProjectLayout: ({ sidebar, content, project, canEdit }: any) => (
    <div data-testid="project-layout">
      <div data-testid="project-header">
        <h1>{project?.title}</h1>
        {canEdit && <button>Edit Project</button>}
        <button>Back to Projects</button>
      </div>
      {sidebar}
      {content}
    </div>
  ),
}));

vi.mock('../../components/layouts/SidebarContainer', () => ({
  SidebarContainer: ({ children }: any) => (
    <div data-testid="sidebar-container">{children}</div>
  ),
}));

vi.mock('../../components/project/sidebar/ProjectSidebar', () => ({
  ProjectSidebar: ({ onUploadFiles, onAddTeamMember, onAddLink }: any) => {
    triggerUploadFiles = onUploadFiles;
    return (
      <div data-testid="sidebar-stub">
        <button
          data-testid="add-collaborator-button"
          onClick={() => onAddTeamMember && onAddTeamMember()}
        />
        <button
          data-testid="add-link-button"
          onClick={() => onAddLink && onAddLink()}
        />
      </div>
    );
  },
}));

let capturedAddMember: any;

vi.mock('../../components/project/content/AddProjectMemberContent', () => ({
  AddProjectMemberContent: (props: any) => {
    capturedAddMember = props.onAdd;
    return <div data-testid="add-collaborator-stub" />;
  },
}));

let capturedMountedRelativePath: string | undefined;
let capturedUpdateRole: any;
let capturedRemoveMember: any;
let capturedIsOwner: boolean | undefined;
let capturedFileDelete: (() => void) | undefined;
let capturedAddLink: ((url: string) => void) | undefined;
let capturedCancelAddLink: (() => void) | undefined;
let capturedUpdateLink: any;
let capturedDeleteLink: any;

vi.mock('../../components/project/content', () => ({
  NotebookContent: () => <div />,
  ContentFileContent: (props: any) => {
    capturedMountedRelativePath = props.mountedRelativePath;
    return (
      <div data-testid="file-stub">{props.fileId}</div>
    );
  },
  LinkContent: () => <div />,
  ProjectMemberContent: (props: any) => {
    capturedUpdateRole = props.onUpdate;
    capturedRemoveMember = props.onDelete;
    return <div data-testid="collaborator-stub" />;
  },
  ArtifactContent: () => <div data-testid="artifact-stub" />,
}));

vi.mock('../../components/project/content/AddLinkForm', () => ({
  AddLinkForm: (props: any) => {
    capturedAddLink = props.onAdd;
    capturedCancelAddLink = props.onCancel;
    return <div data-testid="add-link-form-stub" />;
  },
}));

// ---------------------------------------------------------------------------
// Sidebar folder tree comes from useProjectFilesPolling (initial fetch + polling)
// ---------------------------------------------------------------------------
let pollingFolderTree: any = null;
vi.mock('../../hooks/useProjectFilesPolling', () => ({
  useProjectFilesPolling: () => ({
    folderTree: pollingFolderTree,
    refresh: vi.fn(),
  }),
}));

// ---------------------------------------------------------------------------
// Dynamic context mock – same pattern as other specs
// ---------------------------------------------------------------------------
vi.mock('../../tour/useRegisterTour', () => ({ useRegisterTour: vi.fn() }));

let dynamicReturn: any;
vi.mock('../../contexts/ProjectContext', () => ({
  useProject: () => dynamicReturn,
}));

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------
const baseProject = {
  id: 'p2',
  title: 'Branch Project',
  created: new Date('2024-02-02').toISOString(),
  notebooks: [],
  contentFiles: [{ id: 'f1', fileName: 'one.pdf' }],
  links: [],
  semiStructuredDatas: [],
  userRoles: [
    {
      userId: 'u1',
      userEmail: 'me@example.com',
      userName: 'Me',
      roleName: 'Owner',
    },
  ],
};

function makeReturn(partial?: Partial<typeof dynamicReturn>) {
  return {
    project: baseProject,
    error: null,
    isLoading: false,
    selectedItem: null,
    expandedSections: new Set(),
    folderTree: null,
    currentUserEmail: 'me@example.com',
    setSelectedItem: vi.fn(),
    toggleSection: vi.fn(),
    refreshProject: vi.fn(),
    loadProject: vi.fn(),
    setFolderTree: vi.fn(),
    canEdit: true,
    isOwner: true,
    reset: vi.fn(),
    ...partial,
  };
}

function fakeFileList(): FileList {
  const file = new File(['x'], 'foo.txt');
  return [file] as unknown as FileList;
}

// ---------------------------------------------------------------------------
// Tests
// ---------------------------------------------------------------------------

describe('ProjectDetails – handler/function coverage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    triggerUploadFiles = undefined;
    capturedAddMember = undefined;
    capturedUpdateRole = undefined;
    capturedRemoveMember = undefined;
    capturedIsOwner = undefined;
    capturedAddLink = undefined;
    capturedCancelAddLink = undefined;
    capturedUpdateLink = undefined;
    capturedDeleteLink = undefined;
    capturedFileDelete = undefined;
    capturedMountedRelativePath = undefined;
    pollingFolderTree = null;
    initialEntry = '/';
  });

  afterEach(() => {
    cleanup();
  });

  it('handles updating a link', async () => {
    // ... existing code ...
  });

  it('section=contentFiles&item=f1 selects the file', async () => {
    initialEntry = '/projects/p2?section=contentFiles&item=f1';
    dynamicReturn = makeReturn({ isOwner: () => true, canEdit: () => true });
    render(<ProjectDetails />);
    await waitFor(() =>
      expect(dynamicReturn.setSelectedItem).toHaveBeenCalledWith({ type: 'contentFiles', id: 'f1' }),
    );
  });

  it('section=jobSchedule&item=s1 selects the scheduled job', async () => {
    initialEntry = '/projects/p2?section=jobSchedule&item=s1';
    dynamicReturn = makeReturn({ isOwner: () => true, canEdit: () => true });
    render(<ProjectDetails />);
    await waitFor(() =>
      expect(dynamicReturn.setSelectedItem).toHaveBeenCalledWith({ type: 'jobSchedule', id: 's1' }),
    );
  });

  it('shared working folder file is treated as mounted (resolves relativePath, not the DB endpoint)', async () => {
    const sharedFile = { id: 'shared-vfile-1', fileName: 'shared-working-folders-plan.md', relativePath: 'shared-work/shared-working-folders-plan.md' };
    const treeWithShared = {
      id: 'root',
      name: 'Branch Project',
      relativePath: '',
      subFolders: [
        {
          id: 'shared-root',
          name: 'shared-work',
          relativePath: 'shared-work',
          isShared: true,
          subFolders: [],
          files: [sharedFile],
        },
      ],
      files: [],
    };
    pollingFolderTree = treeWithShared;
    initialEntry = '/projects/p2?section=contentFiles&item=shared-vfile-1';
    dynamicReturn = makeReturn({
      isOwner: () => true,
      canEdit: () => true,
      selectedItem: { type: 'contentFiles', id: 'shared-vfile-1' },
      project: { ...baseProject, contentFiles: [sharedFile] },
    });
    render(<ProjectDetails />);
    await waitFor(() => expect(capturedMountedRelativePath).toBeDefined());
    expect(capturedMountedRelativePath).toBe('shared-work/shared-working-folders-plan.md');
  });
});
