import React from 'react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen } from '../../test/test-utils';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom';
import Home from '../Home';
import { api } from '../../services/api';

vi.mock('../../services/api', () => ({
  api: {
    projects: {
      getUserProjects: vi.fn(),
      deleteProject: vi.fn(),
    },
    settings: {
      getSections: vi.fn().mockResolvedValue([]),
      getModels: vi.fn().mockResolvedValue([]),
    },
  },
}));

vi.mock('../../contexts/AuthContext', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../contexts/AuthContext')>();
  return { ...actual, useAuth: () => ({ role: 'Admin' }) };
});

vi.mock('../../tour/useRegisterTour', () => ({ useRegisterTour: vi.fn() }));
vi.mock('../../tour/TourStartButton', () => ({ TourStartButton: () => null }));
vi.mock('../../features/guideantsGuide/viewContext', () => ({ usePublishGuideViewContext: vi.fn() }));
vi.mock('../../features/guideantsGuide/GuideAntsGuideButton', () => ({ GuideAntsGuideButton: () => null }));
vi.mock('../../features/notifications/NotificationBell', () => ({ NotificationBell: () => null }));
vi.mock('../../components/common/HeaderUserMenu', () => ({ HeaderUserMenu: () => null }));
vi.mock('../../components/home/AddAiServicesWizard', () => ({ default: () => null }));
vi.mock('../../components/home/EmptyStateVideo', () => ({ default: () => null }));
vi.mock('../../components/home/TabbedContentArea', () => ({
  default: ({ onDelete, onDeleteConfirm }: {
    onDelete: (id: string, e: React.MouseEvent) => void;
    onDeleteConfirm: () => void;
  }) => (
    <div>
      <button type="button" onClick={(e) => onDelete('p1', e)}>Ask delete</button>
      <button type="button" onClick={onDeleteConfirm}>Confirm delete</button>
    </div>
  ),
}));

describe('Home delete project failure', () => {
  beforeEach(() => {
    vi.mocked(api.projects.getUserProjects).mockResolvedValue([
      { id: 'p1', title: 'Project One', description: '', created: '2024-01-01T00:00:00Z' },
    ] as never);
    vi.spyOn(console, 'error').mockImplementation(() => {});
  });
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('shows a toast when deleting a project fails', async () => {
    vi.mocked(api.projects.deleteProject).mockRejectedValue(new Error('project is locked'));
    const user = userEvent.setup();
    render(<Home />);

    await user.click(await screen.findByRole('button', { name: 'Ask delete' }));
    await user.click(screen.getByRole('button', { name: 'Confirm delete' }));

    expect(await screen.findByText("Couldn't delete project")).toBeInTheDocument();
    expect(screen.getByText('project is locked')).toBeInTheDocument();
  });
});
