import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { GuidesTabs } from '../GuidesTabs';

describe('GuidesTabs', () => {
  it('renders guides, assistants and the skill store tab', () => {
    render(<GuidesTabs activeTab="guides" onTabChange={vi.fn()} guidesCount={2} assistantsCount={1} />);

    expect(screen.getByText('Guides')).toBeInTheDocument();
    expect(screen.getByText('Assistants')).toBeInTheDocument();
    expect(screen.getByText('Skill store')).toBeInTheDocument();
  });

  it('reports the skill store tab id when clicked', async () => {
    const onTabChange = vi.fn();
    render(<GuidesTabs activeTab="guides" onTabChange={onTabChange} />);

    await userEvent.click(screen.getByText('Skill store'));

    expect(onTabChange).toHaveBeenCalledWith('skillstore');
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
});
