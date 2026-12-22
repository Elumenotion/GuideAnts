import { describe, it, expect, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import BaseEntityEditor from '../BaseEntityEditor';
import { api } from '../../../../services/api';
import { resetLoadErrorKeysForTests } from '../../../../features/notifications/errorToasts';

vi.mock('../../../../services/api');
vi.mock('../../../../contexts/AuthContext', () => ({
  useAuth: () => ({ role: 'User', status: 'authenticated', user: null }),
}));
vi.mock('../../../../tour/TourStartButton', () => ({ TourStartButton: () => null, default: () => null }));
vi.mock('../../../../tour/useRegisterTour', () => ({ useRegisterTour: vi.fn() }));

const toastMock = vi.hoisted(() => ({ showToast: vi.fn(), removeToast: vi.fn() }));
vi.mock('../../../common/Toast', () => ({ useToast: () => toastMock }));

const renderEditor = () =>
  render(
    <MemoryRouter>
      <BaseEntityEditor entityType="guide" />
    </MemoryRouter>
  );

describe('BaseEntityEditor load errors', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetLoadErrorKeysForTests();
    vi.spyOn(console, 'error').mockImplementation(() => {});
  });

  it('shows a toast when the model catalog fails to load', async () => {
    vi.mocked(api.guides.catalogs.models).mockRejectedValue(new Error('catalog down'));
    renderEditor();
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load model catalog", message: 'catalog down' })
      )
    );
  });

  it('does not repeat the model catalog error on remount', async () => {
    vi.mocked(api.guides.catalogs.models).mockRejectedValue(new Error('catalog down'));
    const first = renderEditor();
    await waitFor(() => expect(toastMock.showToast).toHaveBeenCalledTimes(1));
    first.unmount();
    renderEditor();
    await waitFor(() => expect(api.guides.catalogs.models).toHaveBeenCalledTimes(2));
    expect(toastMock.showToast).toHaveBeenCalledTimes(1);
  });
  it('shows a toast once when the runtime compatibility check fails during save', async () => {
    vi.mocked(api.guides.catalogs.models).mockResolvedValue([]);
    vi.mocked(api.guides.guides.validateRuntime).mockRejectedValue(new Error('validate down'));
    vi.mocked(api.guides.guides.create).mockRejectedValue(new Error('stop after validation'));
    renderEditor();
    fireEvent.change(await screen.findByLabelText(/^name/i), { target: { value: 'My guide' } });
    fireEvent.change(screen.getByLabelText(/^description/i), { target: { value: 'A description' } });
    const save = screen.getByRole('button', { name: /save guide/i });
    fireEvent.click(save);
    await waitFor(() =>
      expect(toastMock.showToast).toHaveBeenCalledWith(
        expect.objectContaining({ type: 'error', title: "Couldn't load runtime compatibility", message: 'validate down' })
      )
    );
    const callsFor = () =>
      toastMock.showToast.mock.calls.filter(([t]) => t.title === "Couldn't load runtime compatibility").length;
    await waitFor(() => expect(api.guides.guides.validateRuntime).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByRole('button', { name: /save guide/i }));
    await waitFor(() => expect(api.guides.guides.validateRuntime).toHaveBeenCalledTimes(2));
    expect(callsFor()).toBe(1);
  });
});
