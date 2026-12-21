import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '../../../../test/test-utils';
import '@testing-library/jest-dom';
import { ProjectGuideAuthContent } from '../ProjectGuideAuthContent';

vi.mock('../../../../services/api', () => ({
  api: {
    projects: {
      notebookTemplates: { getById: vi.fn().mockRejectedValue(new Error('not needed')) },
      externalAuth: { list: vi.fn().mockResolvedValue([]), oauth: { status: vi.fn() } },
    },
  },
}));

describe('ProjectGuideAuthContent oauthError redirect', () => {
  it('shows a toast and clears the param when OAuth sign-in failed', async () => {
    const replaceSpy = vi.spyOn(window.history, 'replaceState');
    render(<ProjectGuideAuthContent projectId="p1" templateId="t1" />, {
      initialRoute: '/projects/p1?oauthError=callback_failed',
    });

    expect(await screen.findByText("Couldn't complete sign-in")).toBeInTheDocument();
    expect(replaceSpy).toHaveBeenCalled();
    replaceSpy.mockRestore();
  });

  it('shows nothing when there is no oauthError', async () => {
    render(<ProjectGuideAuthContent projectId="p1" templateId="t1" />, { initialRoute: '/projects/p1' });
    await screen.findByText(/Failed to load guide authorization details/);
    expect(screen.queryByText("Couldn't complete sign-in")).not.toBeInTheDocument();
  });
});
