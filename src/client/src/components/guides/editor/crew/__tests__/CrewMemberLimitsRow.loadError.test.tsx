import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { CrewMemberLimitsRow } from '../CrewMemberLimitsRow';
import { api } from '../../../../../services/api';
import { resetLoadErrorKeysForTests } from '../../../../../features/notifications/errorToasts';

vi.mock('../../../../../services/api', () => ({
  api: { guides: { assistants: { get: vi.fn() } } },
}));

const toastMock = vi.hoisted(() => ({ showToast: vi.fn(), removeToast: vi.fn() }));
vi.mock('../../../../common/Toast', () => ({ useToast: () => toastMock }));

const renderRow = () =>
  render(
    <MemoryRouter>
      <CrewMemberLimitsRow assistantId="a1" assistantName="Helper" />
    </MemoryRouter>
  );

describe('CrewMemberLimitsRow load error', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetLoadErrorKeysForTests();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.guides.assistants.get).mockRejectedValue(new Error('limits down'));
  });

  it('shows a toast when loading crew tool limits fails', async () => {
    renderRow();
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load crew tool limits", message: 'limits down' })
      )
    );
  });

  it('does not repeat on re-render or remount', async () => {
    const first = renderRow();
    await waitFor(() => expect(toastMock.showToast).toHaveBeenCalledTimes(1));
    first.unmount();
    renderRow();
    await waitFor(() => expect(api.guides.assistants.get).toHaveBeenCalledTimes(2));
    expect(toastMock.showToast).toHaveBeenCalledTimes(1);
  });
});
