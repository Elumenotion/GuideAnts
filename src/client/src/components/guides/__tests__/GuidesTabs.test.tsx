import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { GuidesTabs } from '../GuidesTabs';

describe('GuidesTabs', () => {
  it('renders guides, assistants and the skill store; the API endpoints tab is opt-in', () => {
    render(<GuidesTabs activeTab="guides" onTabChange={vi.fn()} guidesCount={2} assistantsCount={1} />);

    expect(screen.getByText('Guides')).toBeInTheDocument();
    expect(screen.getByText('Assistants')).toBeInTheDocument();
    expect(screen.getByText('Skill store')).toBeInTheDocument();
    // Defect fix: the API Endpoints tab is project-scoped only and must not
    // appear by default (the global guides surface renders this component).
    expect(screen.queryByText('API Endpoints')).not.toBeInTheDocument();
  });

  it('renders the API endpoints tab when showApiEndpoints is set (project surface)', () => {
    render(<GuidesTabs activeTab="guides" onTabChange={vi.fn()} showApiEndpoints />);

    expect(screen.getByText('API Endpoints')).toBeInTheDocument();
  });

  it('reports the skill store tab id when clicked', async () => {
    const onTabChange = vi.fn();
    render(<GuidesTabs activeTab="guides" onTabChange={onTabChange} />);

    await userEvent.click(screen.getByText('Skill store'));

    expect(onTabChange).toHaveBeenCalledWith('skillstore');
  });

  it('reports the apiendpoints tab id when clicked', async () => {
    const onTabChange = vi.fn();
    render(<GuidesTabs activeTab="guides" onTabChange={onTabChange} showApiEndpoints />);

    await userEvent.click(screen.getByText('API Endpoints'));

    expect(onTabChange).toHaveBeenCalledWith('apiendpoints');
  });

  it('marks the active tab with the active border class', () => {
    const { rerender } = render(
      <GuidesTabs activeTab="skillstore" onTabChange={vi.fn()} />,
    );
    const active = screen.getByText('Skill store').closest('button') as HTMLButtonElement;
    expect(active.className).toContain('border-blue-500');

    rerender(<GuidesTabs activeTab="guides" onTabChange={vi.fn()} />);
    expect(active.className).not.toContain('border-blue-500');
  });

  it('renders the API endpoints tab to the right of the skill store tab', () => {
    render(<GuidesTabs activeTab="guides" onTabChange={vi.fn()} showApiEndpoints />);

    const tabs = screen.getAllByRole('button');
    const skillStoreIndex = tabs.findIndex((b) => b.textContent?.includes('Skill store'));
    const apiEndpointsIndex = tabs.findIndex((b) => b.textContent?.includes('API Endpoints'));
    expect(skillStoreIndex).toBeGreaterThanOrEqual(0);
    expect(apiEndpointsIndex).toBeGreaterThan(skillStoreIndex);
  });
});
