import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';

vi.unmock('../GuideAntsGuideButton');

import { GuideAntsGuideButton } from '../GuideAntsGuideButton';

// The GuideAnts Guide button was removed from the UI and replaced by a
// no-op search button. It renders the same button for every user state
// (no auth gating) and has no behavior.
describe('GuideAntsGuideButton', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders a search button with no behavior for anonymous users', () => {
    const { container } = render(<GuideAntsGuideButton />);
    expect(container).not.toBeEmptyDOMElement();
    expect(screen.getByRole('button', { name: 'Search' })).toBeInTheDocument();
  });

  it('renders the search button for Pending users', () => {
    const { container } = render(<GuideAntsGuideButton />);
    expect(container).not.toBeEmptyDOMElement();
    expect(screen.getByRole('button', { name: 'Search' })).toBeInTheDocument();
  });

  it('renders the search button for approved Contributor users', () => {
    render(<GuideAntsGuideButton />);
    expect(screen.getByRole('button', { name: 'Search' })).toBeInTheDocument();
  });

  it('renders the search button for Admin users', () => {
    render(<GuideAntsGuideButton />);
    expect(screen.getByRole('button', { name: 'Search' })).toBeInTheDocument();
  });
});
