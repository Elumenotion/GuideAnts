import { useState } from 'react';
import { FiSearch } from 'react-icons/fi';
import { useParams } from 'react-router';
// GuideAnts Guide toggle button removed from the UI; replaced by the search button + flyout.
// import { FiMessageCircle } from 'react-icons/fi';
// import { useAuth } from '../../contexts/AuthContext';
// import { useGuideAntsGuide } from './GuideAntsGuideProvider';
import { ConversationSearchFlyout } from './ConversationSearchFlyout';

// Search scope levels. Explicitly declared at each call site; defines which
// domain the search panel covers.
export type GuideButtonScope = 'global' | 'project' | 'notebook';

interface GuideAntsGuideButtonProps {
  /** Search scope declared by the page that renders the button. */
  scope: GuideButtonScope;
}

/**
 * Header search button. Opens the conversation search flyout scoped to the
 * declared level: global searches everything visible, project/notebook use
 * the ids from the current route. The project layout's button is project
 * scope for project routes and global for the rest (it also serves the
 * guides dashboard route).
 */
export function GuideAntsGuideButton({ scope }: GuideAntsGuideButtonProps) {
  // const { status, role } = useAuth();
  // const { isOpen, toggle } = useGuideAntsGuide();

  // if (status !== 'authenticated' || role === 'Pending') {
  //   return null;
  // }

  // return (
  //   <button
  //     type="button"
  //     onClick={() => {
  //       void toggle();
  //     }}
  //     aria-label="GuideAnts Guide"
  //     aria-pressed={isOpen}
  //     title="GuideAnts Guide"
  //     className={`h-10 w-10 border rounded-md transition-colors flex items-center justify-center ${
  //       isOpen ? 'border-blue-400 bg-blue-50 text-blue-700' : 'border-gray-300 hover:bg-gray-50 text-gray-700 bg-white'
  //     }`}
  //     data-tour-id="guideants-guide.button"
  //     data-guideants-guide-trigger="true"
  //   >
  //     <FiMessageCircle className="h-4 w-4" />
  //     <span className="sr-only">GuideAnts Guide</span>
  //   </button>
  // );

  const [isOpen, setIsOpen] = useState(false);
  const params = useParams<{ projectId?: string; notebookId?: string }>();

  // Resolve the initial scope and ids from the declared scope and route.
  // The flyout may override the scope to a broader level using these ids.
  let effectiveScope = scope;
  const projectId = params.projectId;
  const notebookId = params.notebookId;
  if (scope === 'project' && !projectId) {
    // ProjectLayout also serves non-project routes (e.g. the global guides
    // dashboard); nothing project-scoped is available there.
    effectiveScope = 'global';
  }
  if (scope === 'notebook' && !notebookId) {
    effectiveScope = projectId ? 'project' : 'global';
  }

  return (
    <>
      <button
        type="button"
        onClick={() => setIsOpen(true)}
        aria-label="Search"
        aria-pressed={isOpen}
        title="Search"
        data-search-scope={scope}
        className="h-10 w-10 border rounded-md transition-colors flex items-center justify-center border-gray-300 hover:bg-gray-50 text-gray-700 bg-white"
      >
        <FiSearch className="h-4 w-4" />
        <span className="sr-only">Search</span>
      </button>
      {isOpen ? (
        <ConversationSearchFlyout
          initialScope={effectiveScope}
          projectId={projectId}
          notebookId={notebookId}
          onClose={() => setIsOpen(false)}
        />
      ) : null}
    </>
  );
}
