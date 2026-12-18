import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import GuideUsagePage from '../GuideUsagePage';
import { api } from '../../services/api';
import { guideUsageApi } from '../../services/guideUsageApi';
import { resetLoadErrorKeysForTests } from '../../features/notifications/errorToasts';

vi.mock('../../services/api');
vi.mock('../../services/guideUsageApi');

const toastMock = vi.hoisted(() => ({ showToast: vi.fn(), removeToast: vi.fn() }));
vi.mock('../../components/common/Toast', () => ({ useToast: () => toastMock }));

const renderPage = (entityId = 'g1') =>
  render(
    <MemoryRouter initialEntries={[`/guides/${entityId}/usage`]}>
      <Routes>
        <Route path="/guides/:guideId/usage" element={<GuideUsagePage />} />
      </Routes>
    </MemoryRouter>
  );

describe('GuideUsagePage load error', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetLoadErrorKeysForTests();
    vi.spyOn(console, 'error').mockImplementation(() => {});
    vi.mocked(api.guides.guides.get).mockRejectedValue(new Error('entity down'));
    vi.mocked(guideUsageApi.getGuideUsageSummary).mockReturnValue(new Promise(() => {}));
  });

  it('shows a toast when the guide fails to load', async () => {
    renderPage();
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load entity", message: 'entity down' })
      )
    );
  });

  it('does not repeat when the page is opened again', async () => {
    const first = renderPage();
    await waitFor(() => expect(toastMock.showToast).toHaveBeenCalledTimes(1));
    first.unmount();
    renderPage('g2');
    await waitFor(() => expect(api.guides.guides.get).toHaveBeenCalledTimes(2));
    expect(toastMock.showToast).toHaveBeenCalledTimes(1);
  });
});
