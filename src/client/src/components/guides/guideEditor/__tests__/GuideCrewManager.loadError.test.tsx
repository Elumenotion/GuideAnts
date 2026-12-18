import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { GuideCrewManager } from '../GuideCrewManager';
import { api } from '../../../../services/api';
import { resetLoadErrorKeysForTests } from '../../../../features/notifications/errorToasts';

vi.mock('../../../../services/api', () => ({
  api: {
    guides: {
      assistants: { list: vi.fn(), get: vi.fn() },
      catalogs: { globalAssistants: vi.fn() },
    },
  },
}));

const toastMock = vi.hoisted(() => ({ showToast: vi.fn(), removeToast: vi.fn() }));
vi.mock('../../../common/Toast', () => ({ useToast: () => toastMock }));

const renderManager = () =>
  render(
    <MemoryRouter>
      <GuideCrewManager
        selectedAssistantIds={[]}
        crewMemberLimitById={{}}
        crewMemberInvocationLimits={{}}
        crewMemberExcludeTurnContext={{}}
        onChange={() => {}}
        onInvocationLimitChange={() => {}}
        onExcludeTurnContextChange={() => {}}
      />
    </MemoryRouter>
  );

describe('GuideCrewManager load error', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetLoadErrorKeysForTests();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.guides.assistants.list).mockRejectedValue(new Error('assistants down'));
    vi.mocked(api.guides.catalogs.globalAssistants).mockResolvedValue([]);
  });

  it('shows a toast when loading assistants fails', async () => {
    renderManager();
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load assistants", message: 'assistants down' })
      )
    );
  });

  it('does not repeat on re-render or remount', async () => {
    const first = renderManager();
    await waitFor(() => expect(toastMock.showToast).toHaveBeenCalledTimes(1));
    first.unmount();
    renderManager();
    await waitFor(() => expect(api.guides.assistants.list).toHaveBeenCalledTimes(2));
    expect(toastMock.showToast).toHaveBeenCalledTimes(1);
  });
});
