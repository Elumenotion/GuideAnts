import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import NewProject from '../NewProject';
import { api } from '../../services/api';
import type { TeamReadDto } from '../../types/team';

const mockNavigate = vi.fn();

vi.mock('react-router', async () => {
  const actual = await vi.importActual<typeof import('react-router')>('react-router');
  return {
    ...actual,
    useNavigate: () => mockNavigate,
  };
});

vi.mock('../../services/api', () => ({
  api: {
    teams: { me: vi.fn() },
    projects: { create: vi.fn() },
  },
}));

vi.mock('../../tour/useRegisterTour', () => ({
  useRegisterTour: vi.fn(),
}));

vi.mock('../../tour/TourStartButton', () => ({
  TourStartButton: () => null,
}));
vi.mock('../../components/common/HomeButton', () => ({
  HomeButton: () => <button type="button">Home</button>,
}));
vi.mock('../../components/common/GuidesButton', () => ({
  GuidesButton: () => <button type="button">Guides</button>,
}));
vi.mock('../../components/common/SettingsButton', () => ({
  SettingsButton: () => <button type="button">Settings</button>,
}));


const team = (teamId: string, name: string): TeamReadDto => ({
  teamId,
  name,
  teamRole: 'Contributor',
  memberCount: 2,
  projectCount: 0,
});

describe('NewProject', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    (api.projects.create as ReturnType<typeof vi.fn>).mockResolvedValue({ id: 'new-project-id' });
  });

  const renderPage = () =>
    render(
      <MemoryRouter>
        <NewProject />
      </MemoryRouter>,
    );

  it('defaults the team selection to the first returned team, without re-sorting', async () => {
    // Return order deliberately differs from alphabetical order (R-1): the
    // default must be the first entry, not the alphabetically-smallest name.
    (api.teams.me as ReturnType<typeof vi.fn>).mockResolvedValue([
      team('team-z', 'Zebra Team'),
      team('team-a', 'Alpha Team'),
    ]);

    renderPage();

    const select = await screen.findByLabelText(/^team$/i);
    expect((select as HTMLSelectElement).value).toBe('team-z');

    await userEvent.type(screen.getByLabelText(/project title/i), 'My Project');
    await userEvent.click(screen.getByRole('button', { name: /create project/i }));

    await waitFor(() =>
      expect(api.projects.create).toHaveBeenCalledWith({
        title: 'My Project',
        description: undefined,
        teamId: 'team-z',
      }),
    );
    expect(mockNavigate).toHaveBeenCalledWith('/projects/new-project-id');
  });

  it('submits the teamId of the changed pick', async () => {
    (api.teams.me as ReturnType<typeof vi.fn>).mockResolvedValue([
      team('team-a', 'Alpha Team'),
      team('team-z', 'Zebra Team'),
    ]);

    renderPage();

    const select = await screen.findByLabelText(/^team$/i);
    await userEvent.selectOptions(select, 'team-z');
    await userEvent.type(screen.getByLabelText(/project title/i), 'Picked Project');
    await userEvent.click(screen.getByRole('button', { name: /create project/i }));

    await waitFor(() =>
      expect(api.projects.create).toHaveBeenCalledWith({
        title: 'Picked Project',
        description: undefined,
        teamId: 'team-z',
      }),
    );
  });

  it('blocks submit and shows the no-teams message when the caller has no teams', async () => {
    (api.teams.me as ReturnType<typeof vi.fn>).mockResolvedValue([]);

    renderPage();

    expect(
      await screen.findByText(/not a member of any team yet/i),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /create project/i })).toBeDisabled();

    await userEvent.type(screen.getByLabelText(/project title/i), 'Orphan Project');
    expect(api.projects.create).not.toHaveBeenCalled();
  });

  it('disables submit and shows an error when the teams fetch fails', async () => {
    (api.teams.me as ReturnType<typeof vi.fn>).mockRejectedValue(new Error('Teams unavailable'));

    renderPage();

    expect(await screen.findByText('Teams unavailable')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /create project/i })).toBeDisabled();
    expect(api.projects.create).not.toHaveBeenCalled();
  });

  it('keeps submit disabled while teams are loading', () => {
    (api.teams.me as ReturnType<typeof vi.fn>).mockImplementation(
      () => new Promise(() => undefined),
    );

    renderPage();

    expect(screen.getByRole('button', { name: /create project/i })).toBeDisabled();
  });

  it('still requires a title', async () => {
    (api.teams.me as ReturnType<typeof vi.fn>).mockResolvedValue([team('team-a', 'Alpha Team')]);

    renderPage();
    await screen.findByLabelText(/^team$/i);
    await userEvent.click(screen.getByRole('button', { name: /create project/i }));

    expect(await screen.findByText('Project title is required')).toBeInTheDocument();
    expect(api.projects.create).not.toHaveBeenCalled();
  });
});
