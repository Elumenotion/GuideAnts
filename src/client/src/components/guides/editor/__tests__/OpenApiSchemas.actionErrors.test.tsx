import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor } from '../../../../test/test-utils';
import userEvent from '@testing-library/user-event';
import { OpenApiSchemas } from '../OpenApiSchemas';
import { api } from '../../../../services/api';
import type { CustomToolDto, OpenApiOperation } from '../../../../types/guides';

const toolSourceMocks = vi.hoisted(() => ({
  updateServerUrlInSpec: vi.fn((spec: string) => spec),
}));

vi.mock('../toolSources/openApiToolSource', async () => {
  const actual = await vi.importActual<typeof import('../toolSources/openApiToolSource')>(
    '../toolSources/openApiToolSource',
  );
  return {
    ...actual,
    // The spec in these tests is deliberately unparseable, so give the list a fixed operation to act on.
    extractTools: () => [{ operationId: 'getThing', method: 'GET', path: '/thing', summary: 'Get thing' }],
    updateServerUrlInSpec: toolSourceMocks.updateServerUrlInSpec,
  };
});

vi.mock('../toolSources/StructuredOperationEditor', () => ({
  StructuredOperationEditor: ({ onSave }: { onSave: (id: string, fragment: string) => Promise<void> }) => (
    <button type="button" onClick={() => void onSave('op-1', '{}')}>
      Mock save operation
    </button>
  ),
}));

vi.mock('../../../../services/api', () => ({
  api: { guides: { operations: { update: vi.fn() } } },
}));

const savedOperation: OpenApiOperation = {
  id: 'op-1',
  operationId: 'getThing',
  method: 'GET',
  path: '/thing',
  summary: 'Get thing',
  schemaFragment: '{}',
  toolDefinition: '',
};

function makeTool(): CustomToolDto {
  return {
    name: 'api.example.com',
    apiHost: 'api.example.com',
    openApiSpec: 'this is not json',
    operations: [savedOperation],
  } as unknown as CustomToolDto;
}

function renderSchemas() {
  return render(
    <OpenApiSchemas
      customTools={[makeTool()]}
      environmentVariables={[]}
      onCustomToolsChange={vi.fn()}
      onEnvironmentVariablesChange={vi.fn()}
    />,
  );
}

describe('OpenApiSchemas action failures', () => {
  beforeEach(() => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    toolSourceMocks.updateServerUrlInSpec.mockImplementation((spec: string) => spec);
  });
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('shows a toast when updating the server URL fails', async () => {
    toolSourceMocks.updateServerUrlInSpec.mockImplementation(() => {
      throw new Error('bad spec');
    });
    const user = userEvent.setup();
    render(
      <OpenApiSchemas
        customTools={[{ ...makeTool(), openApiSpec: '{"servers":[{"url":"https://api.example.com"}],"paths":{}}' } as unknown as CustomToolDto]}
        environmentVariables={[]}
        onCustomToolsChange={vi.fn()}
        onEnvironmentVariablesChange={vi.fn()}
      />,
    );
    await user.type(screen.getByPlaceholderText('https://api.example.com'), 'h');
    expect(await screen.findByText("Couldn't update server URL")).toBeInTheDocument();
  });

  it('shows a toast when adding an operation fails', async () => {
    const user = userEvent.setup();
    renderSchemas();
    await user.click(await screen.findByRole('button', { name: /Add Operation/ }));
    expect(await screen.findByText("Couldn't add operation")).toBeInTheDocument();
  });

  it('shows a toast when opening the operation editor fails', async () => {
    const user = userEvent.setup();
    // Same tool, but the operation list has no saved record so the editor must parse the spec itself.
    render(
      <OpenApiSchemas
        customTools={[{ ...makeTool(), operations: [] } as unknown as CustomToolDto]}
        environmentVariables={[]}
        onCustomToolsChange={vi.fn()}
        onEnvironmentVariablesChange={vi.fn()}
      />,
    );
    await user.click(await screen.findByTitle('Edit operation'));
    expect(await screen.findByText("Couldn't open operation editor")).toBeInTheDocument();
  });

  it('shows a toast when deleting an operation fails', async () => {
    const user = userEvent.setup();
    const tool = makeTool();
    tool.operations = [{ ...savedOperation, schemaFragment: 'also not json' }];
    render(
      <OpenApiSchemas
        customTools={[tool]}
        environmentVariables={[]}
        onCustomToolsChange={vi.fn()}
        onEnvironmentVariablesChange={vi.fn()}
      />,
    );
    await user.click(await screen.findByTitle('Delete operation'));
    await user.click(await screen.findByRole('button', { name: 'Delete' }));
    expect(await screen.findByText("Couldn't delete operation")).toBeInTheDocument();
  });

  it('shows a toast when syncing a saved operation back to the schema fails', async () => {
    vi.mocked(api.guides.operations.update).mockResolvedValue(savedOperation);
    const user = userEvent.setup();
    renderSchemas();
    await user.click(await screen.findByTitle('Edit operation'));
    await user.click(await screen.findByRole('button', { name: 'Mock save operation' }));
    await waitFor(() => expect(api.guides.operations.update).toHaveBeenCalled());
    expect(await screen.findByText("Couldn't sync operation to schema")).toBeInTheDocument();
  });
});
