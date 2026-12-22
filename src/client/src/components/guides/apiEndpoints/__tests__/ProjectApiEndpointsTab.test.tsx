import { describe, expect, it, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ProjectApiEndpointsTab } from '../ProjectApiEndpointsTab';
import { api } from '../../../../services/api';

vi.mock('../../../../services/api', () => ({
  api: {
    projects: {
      getProject: vi.fn(),
    },
    guides: {
      projectGuides: {
        list: vi.fn(),
      },
      guides: {
        getProjectPublishedApi: vi.fn(),
        list: vi.fn(),
        updateProjectPublishedApi: vi.fn(),
        addProjectPublishedApiModel: vi.fn(),
        updateProjectPublishedApiModel: vi.fn(),
        removeProjectPublishedApiModel: vi.fn(),
        generateProjectPublishedApiKey: vi.fn(),
        removeProjectPublishedApiKey: vi.fn(),
      },
    },
  },
}));

const mocked = api.guides.guides as unknown as {
  getProjectPublishedApi: ReturnType<typeof vi.fn>;
  list: ReturnType<typeof vi.fn>;
  projectGuidesList: ReturnType<typeof vi.fn>;
  updateProjectPublishedApi: ReturnType<typeof vi.fn>;
  addProjectPublishedApiModel: ReturnType<typeof vi.fn>;
  updateProjectPublishedApiModel: ReturnType<typeof vi.fn>;
  removeProjectPublishedApiModel: ReturnType<typeof vi.fn>;
  generateProjectPublishedApiKey: ReturnType<typeof vi.fn>;
  removeProjectPublishedApiKey: ReturnType<typeof vi.fn>;
};

const PROJECT_ID = '11111111-2222-3333-4444-555555555555';

const guides = [
  { id: 'guide-1', name: 'Researcher', toolCount: 0, crewMemberCount: 0, created: '', description: '' },
  { id: 'guide-2', name: 'Writer', toolCount: 0, crewMemberCount: 0, created: '', description: '' },
];

function configured(overrides: Record<string, unknown> = {}) {
  return {
    projectId: PROJECT_ID,
    active: true,
    hasApiKey: false,
    models: [],
    ...overrides,
  };
}

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(api.guides.projectGuides.list).mockResolvedValue(guides);
  vi.mocked(api.projects.getProject).mockResolvedValue({ id: PROJECT_ID, teamId: null } as never);
  mocked.list.mockResolvedValue(guides);
});

describe('ProjectApiEndpointsTab', () => {
  it('shows the empty state when the project has no configuration', async () => {
    mocked.getProjectPublishedApi.mockResolvedValue(null);
    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);

    expect(await screen.findByText('No endpoints')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Enable API' })).toBeInTheDocument();
  });

  it('base URL reflects the project id', async () => {
    mocked.getProjectPublishedApi.mockResolvedValue(configured());
    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);

    await waitFor(() => {
      const codes = screen
        .getAllByText((_, el) => el?.tagName === 'CODE')
        .map((el) => el.textContent ?? '');
      expect(codes.some((t) => t.includes(`/api/published/project/${PROJECT_ID}/v1`))).toBe(true);
    });
  });

  it('adds a guide as a model', async () => {
    mocked.getProjectPublishedApi.mockResolvedValue(configured());
    mocked.addProjectPublishedApiModel.mockResolvedValue(
      configured({
        models: [
          {
            id: 'model-1',
            guideId: 'guide-1',
            guideName: 'Researcher',
            modelName: null,
            effectiveModelName: 'Researcher',
            enabled: true,
            created: '',
          },
        ],
      })
    );

    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);
    await screen.findByRole('button', { name: 'Add guide' });

    await userEvent.click(screen.getByRole('button', { name: 'Add guide' }));
    await userEvent.selectOptions(screen.getByLabelText('Guide'), 'guide-1');
    await userEvent.click(screen.getByRole('button', { name: 'Add model' }));

    await waitFor(() => {
      expect(mocked.addProjectPublishedApiModel).toHaveBeenCalledWith(PROJECT_ID, {
        guideId: 'guide-1',
        modelName: null,
        enabled: true,
      });
    });
    expect(await screen.findByRole('listitem')).toHaveTextContent('Researcher');
  });

  it('excludes already-configured guides from the picker', async () => {
    mocked.getProjectPublishedApi.mockResolvedValue(
      configured({
        models: [
          {
            id: 'model-1',
            guideId: 'guide-1',
            guideName: 'Researcher',
            modelName: null,
            effectiveModelName: 'Researcher',
            enabled: true,
            created: '',
          },
        ],
      })
    );

    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);
    await screen.findByRole('list');

    await userEvent.click(screen.getByRole('button', { name: 'Add guide' }));
    const options = screen.getAllByRole('option').map((o) => o.textContent);
    expect(options).toContain('Writer');
    expect(options).not.toContain('Researcher');
  });

  it('toggles a model enabled state', async () => {
    const model = {
      id: 'model-1',
      guideId: 'guide-1',
      guideName: 'Researcher',
      modelName: null,
      effectiveModelName: 'Researcher',
      enabled: true,
      created: '',
    };
    mocked.getProjectPublishedApi.mockResolvedValue(configured({ models: [model] }));
    mocked.updateProjectPublishedApiModel.mockResolvedValue(
      configured({ models: [{ ...model, enabled: false }] })
    );

    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);
    await screen.findByRole('listitem');

    await userEvent.click(screen.getByLabelText('Researcher enabled'));

    await waitFor(() => {
      expect(mocked.updateProjectPublishedApiModel).toHaveBeenCalledWith(
        PROJECT_ID,
        'model-1',
        expect.objectContaining({ guideId: 'guide-1', enabled: false })
      );
    });
  });

  it('saves a model name override', async () => {
    const model = {
      id: 'model-1',
      guideId: 'guide-1',
      guideName: 'Researcher',
      modelName: null,
      effectiveModelName: 'Researcher',
      enabled: true,
      created: '',
    };
    mocked.getProjectPublishedApi.mockResolvedValue(configured({ models: [model] }));
    mocked.updateProjectPublishedApiModel.mockResolvedValue(
      configured({
        models: [{ ...model, modelName: 'research', effectiveModelName: 'research' }],
      })
    );

    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);
    const item = await screen.findByRole('listitem');
    await userEvent.click(item.querySelector('button[title="Edit model name override"]') as HTMLElement);


    await userEvent.type(screen.getByLabelText('Model name for Researcher'), 'research');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(mocked.updateProjectPublishedApiModel).toHaveBeenCalledWith(
        PROJECT_ID,
        'model-1',
        expect.objectContaining({ modelName: 'research', enabled: true })
      );
    });
  });

  it('removes a model', async () => {
    const model = {
      id: 'model-1',
      guideId: 'guide-1',
      guideName: 'Researcher',
      modelName: null,
      effectiveModelName: 'Researcher',
      enabled: true,
      created: '',
    };
    mocked.getProjectPublishedApi
      .mockResolvedValueOnce(configured({ models: [model] }))
      .mockResolvedValue(configured());
    mocked.removeProjectPublishedApiModel.mockResolvedValue(undefined);

    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);
    await screen.findByRole('listitem');

    await userEvent.click(screen.getByRole('button', { name: 'Remove' }));

    await waitFor(() => {
      expect(mocked.removeProjectPublishedApiModel).toHaveBeenCalledWith(PROJECT_ID, 'model-1');
    });
    expect(await screen.findByText('No models configured. Add a guide to expose it as a model.')).toBeInTheDocument();
  });

  it('shows the generated API key once and marks it configured', async () => {
    mocked.getProjectPublishedApi
      .mockResolvedValueOnce(configured())
      .mockResolvedValue(configured({ hasApiKey: true }));
    mocked.generateProjectPublishedApiKey.mockResolvedValue({
      apiKey: 'gak_project_key',
      warning: 'This API key will only be shown once.',
    });

    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);
    await screen.findByRole('button', { name: 'Generate API Key' });

    await userEvent.click(screen.getByRole('button', { name: 'Generate API Key' }));

    expect(await screen.findByText('gak_project_key')).toBeInTheDocument();
    expect(mocked.generateProjectPublishedApiKey).toHaveBeenCalledWith(PROJECT_ID);
  });

  it('requires confirmation before removing the API key', async () => {
    mocked.getProjectPublishedApi.mockResolvedValue(configured({ hasApiKey: true }));
    mocked.removeProjectPublishedApiKey.mockResolvedValue(undefined);

    render(<ProjectApiEndpointsTab projectId={PROJECT_ID} />);
    await screen.findByRole('button', { name: 'Remove Key' });

    await userEvent.click(screen.getByRole('button', { name: 'Remove Key' }));
    expect(mocked.removeProjectPublishedApiKey).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole('button', { name: 'Confirm Remove' }));
    await waitFor(() => {
      expect(mocked.removeProjectPublishedApiKey).toHaveBeenCalledWith(PROJECT_ID);
    });
  });
});
