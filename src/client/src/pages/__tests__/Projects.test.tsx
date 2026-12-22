import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import Projects from '../Projects';
import { api } from '../../services/api';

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
    projects: {
      getUserProjects: vi.fn(),
      copyProject: vi.fn(),
      deleteProject: vi.fn(),
    },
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


vi.mock('../../features/guideantsGuide/viewContext', () => ({
  usePublishGuideViewContext: vi.fn(),
}));

vi.mock('../../components/ErrorScreen', () => ({
  default: () => <div>ErrorScreen</div>,
}));

vi.mock('../../components/common/ConfirmationDialog', () => ({
  ConfirmationDialog: () => null,
}));

describe('Projects page', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('shows the team name under the description when present', async () => {
    (api.projects.getUserProjects as ReturnType<typeof vi.fn>).mockResolvedValue([
      { id: 'p1', title: 'Alpha', description: 'First project', created: '2026-01-01', teamName: 'Zebra Team' },
      { id: 'p2', title: 'Beta', description: 'Second project', created: '2026-01-02', teamName: 'Alpha Team' },
    ]);

    render(
      <MemoryRouter>
        <Projects />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Zebra Team')).toBeInTheDocument();
    expect(screen.getByText('Alpha Team')).toBeInTheDocument();
  });

  it('omits the team name line when teamName is null or undefined', async () => {
    (api.projects.getUserProjects as ReturnType<typeof vi.fn>).mockResolvedValue([
      { id: 'p1', title: 'Alpha', description: 'First project', created: '2026-01-01', teamName: null },
      { id: 'p2', title: 'Beta', description: 'Second project', created: '2026-01-02' },
    ]);

    render(
      <MemoryRouter>
        <Projects />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Alpha')).toBeInTheDocument();
    expect(screen.getByText('Beta')).toBeInTheDocument();
    expect(screen.queryByText(/team/i)).not.toBeInTheDocument();
  });
});
