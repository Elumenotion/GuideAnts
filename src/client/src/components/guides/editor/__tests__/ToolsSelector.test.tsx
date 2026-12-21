import { describe, it, expect, vi, beforeEach } from 'vitest';
import { useState } from 'react';
import userEvent from '@testing-library/user-event';
import { render, screen, waitFor } from '../../../../test/test-utils';
import { api } from '../../../../services/api';
import { ToolsSelector } from '../ToolsSelector';
import { resetLoadErrorKeysForTests } from '../../../../features/notifications/errorToasts';

vi.mock('../../../../services/api');

const toastMock = vi.hoisted(() => ({ showToast: vi.fn(), removeToast: vi.fn() }));
vi.mock('../../../common/Toast', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../../common/Toast')>()),
  useToast: () => toastMock,
}));

const defaultSelectorProps = {
  customTools: [],
  crewMemberIds: [] as string[],
  sandboxWireApiConfig: {},
  onSandboxWireApiConfigChange: () => {},
};

describe('ToolsSelector', () => {
  const tools = [
    {
      id: 'b0000000-0000-0000-0000-000000000009',
      toolType: 'run_python',
      displayName: 'Run Python',
      description: 'Execute Python in a container.',
      category: 'Code',
      isActive: true,
      displayOrder: 3,
    },
    {
      id: 'b0000000-0000-0000-0000-00000000000a',
      toolType: 'search_notebook',
      displayName: 'Search Notebook',
      description: 'Search inside notebook',
      category: 'Search',
      isActive: true,
      displayOrder: 2,
    },
    {
      id: 'b0000000-0000-0000-0000-000000000001',
      toolType: 'ReadWeb',
      displayName: 'Read Web',
      description: 'Read web page',
      category: 'Search',
      isActive: true,
      displayOrder: 1,
    },
    {
      id: 'b0000000-0000-0000-0000-00000000000b',
      toolType: 'search_project',
      displayName: 'Search Project',
      description: 'Search inside project',
      category: 'Search',
      isActive: true,
      displayOrder: 3,
    },
    {
      id: 'b0000000-0000-0000-0000-00000000000d',
      toolType: 'WebSearch',
      displayName: 'Web Search',
      description: 'Search the web',
      category: 'Search',
      isActive: true,
      displayOrder: 0,
    },
    {
      id: 'b0000000-0000-0000-0000-000000000010',
      toolType: 'InvokeSubAgent',
      displayName: 'Invoke Subagent',
      description: 'Spawns a one-level subagent of this guide.',
      category: 'Agents',
      isActive: true,
      displayOrder: 0,
    },
  ];

  beforeEach(() => {
    vi.clearAllMocks();
    resetLoadErrorKeysForTests();
    vi.mocked(api.guides.catalogs.tools).mockResolvedValue([...tools].reverse());
  });

  it('shows Web Search first in Search category', async () => {
    render(
      <ToolsSelector
        {...defaultSelectorProps}
        selectedToolIds={[]}
        contextOptions={[]}
        requiresRunPython={false}
        onSelectedToolIdsChange={() => {}}
      />
    );

    await screen.findByText('Search');

    await waitFor(() => {
      const searchHeading = screen.getByText('Search');
      const searchSection = searchHeading.closest('.space-y-2') as HTMLElement;
      const names = Array.from(
        searchSection.querySelectorAll('div.text-sm.font-medium.text-gray-900')
      ).map((el) => el.textContent?.trim());

      expect(names.slice(0, 4)).toEqual([
        'Web Search',
        'Read Web',
        'Search Notebook',
        'Search Project',
      ]);
    });
  });

  it('toggles Web Search id in selected tools', async () => {
    const user = userEvent.setup();

    function Harness() {
      const [selected, setSelected] = useState<string[]>([]);
      return (
        <>
          <ToolsSelector
            {...defaultSelectorProps}
            selectedToolIds={selected}
            contextOptions={[]}
            requiresRunPython={false}
            onSelectedToolIdsChange={setSelected}
          />
          <div data-testid="selected-tools">{selected.join(',')}</div>
        </>
      );
    }

    render(<Harness />);

    const checkbox = await screen.findByRole('checkbox', { name: /Web Search/i });
    await user.click(checkbox);

    expect(screen.getByTestId('selected-tools').textContent).toContain('b0000000-0000-0000-0000-00000000000d');
  });

  it('auto-enables and locks Run Python when executable payload is required', async () => {
    function Harness() {
      const [selected, setSelected] = useState<string[]>([]);
      return (
        <>
          <ToolsSelector
            {...defaultSelectorProps}
            selectedToolIds={selected}
            contextOptions={[]}
            requiresRunPython
            onSelectedToolIdsChange={setSelected}
          />
          <div data-testid="selected-tools">{selected.join(',')}</div>
        </>
      );
    }

    render(<Harness />);

    const checkbox = await screen.findByRole('checkbox', { name: /Run Python/i });
    await waitFor(() => {
      expect(checkbox).toBeChecked();
      expect(screen.getByTestId('selected-tools').textContent).toContain('b0000000-0000-0000-0000-000000000009');
    });
    expect(checkbox).toBeDisabled();
    expect(screen.getByText('Required')).toBeInTheDocument();
    expect(screen.getByText(/skill scripts or assets to run/i)).toBeInTheDocument();
  });

  it('shows a toast when loading tools fails', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.guides.catalogs.tools).mockRejectedValue(new Error('tools down'));
    render(
      <ToolsSelector
        {...defaultSelectorProps}
        selectedToolIds={[]}
        contextOptions={[]}
        requiresRunPython={false}
        onSelectedToolIdsChange={() => {}}
      />
    );
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load tools", message: 'tools down' })
      )
    );
  });

  it('does not repeat the tools load error when remounted', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.guides.catalogs.tools).mockRejectedValue(new Error('tools down'));
    const props = {
      ...defaultSelectorProps,
      selectedToolIds: [] as string[],
      contextOptions: [],
      requiresRunPython: false,
      onSelectedToolIdsChange: () => {},
    };
    const first = render(<ToolsSelector {...props} />);
    await waitFor(() => expect(toastMock.showToast).toHaveBeenCalledTimes(1));
    first.unmount();
    render(<ToolsSelector {...props} />);
    await waitFor(() => expect(api.guides.catalogs.tools).toHaveBeenCalledTimes(2));
    expect(toastMock.showToast).toHaveBeenCalledTimes(1);
  });

  it('renders the Invoke Subagent row under its own Agents category heading', async () => {
    render(
      <ToolsSelector
        {...defaultSelectorProps}
        selectedToolIds={[]}
        contextOptions={[]}
        requiresRunPython={false}
        onSelectedToolIdsChange={() => {}}
      />
    );

    await screen.findByText('Agents');

    const heading = screen.getByText('Agents');
    const section = heading.closest('.space-y-2') as HTMLElement;
    expect(section.textContent).toContain('Invoke Subagent');
  });

  it('toggles the Invoke Subagent id in selected tools', async () => {
    const user = userEvent.setup();

    function Harness() {
      const [selected, setSelected] = useState<string[]>([]);
      return (
        <>
          <ToolsSelector
            {...defaultSelectorProps}
            selectedToolIds={selected}
            contextOptions={[]}
            requiresRunPython={false}
            onSelectedToolIdsChange={setSelected}
          />
          <div data-testid="selected-tools">{selected.join(',')}</div>
        </>
      );
    }

    render(<Harness />);

    const checkbox = await screen.findByRole('checkbox', { name: /Invoke Subagent/i });
    await user.click(checkbox);
    expect(screen.getByTestId('selected-tools').textContent).toContain(
      'b0000000-0000-0000-0000-000000000010',
    );

    await user.click(checkbox);
    expect(screen.getByTestId('selected-tools').textContent).not.toContain(
      'b0000000-0000-0000-0000-000000000010',
    );
  });
});
