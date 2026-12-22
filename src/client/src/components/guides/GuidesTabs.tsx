export type GuidesTab = 'guides' | 'assistants' | 'skillstore' | 'apiendpoints';

interface GuidesTabsProps {
  activeTab: GuidesTab;
  onTabChange: (tab: GuidesTab) => void;
  guidesCount?: number;
  assistantsCount?: number;
  /**
   * Show the API Endpoints tab. Project-scoped surfaces only: the tab renders
   * ProjectApiEndpointsTab, which needs a projectId, so the global guides
   * surface must not offer it (defect: tab visible at /guides?tab=apiendpoints).
   */
  showApiEndpoints?: boolean;
  /** Show the Skill store tab. Team-scoped surfaces pass false: the skill
   * store is a global surface, not a team one. */
  showSkillStore?: boolean;
}

export function GuidesTabs({ activeTab, onTabChange, guidesCount, assistantsCount, showApiEndpoints = false, showSkillStore = true }: GuidesTabsProps) {
  return (
    <div className="bg-white border-b px-6" data-tour-id="guides.tabs.container">
      <div className="flex space-x-8">
        <button
          onClick={() => onTabChange('guides')}
          className={`py-3 text-sm font-medium border-b-2 transition-colors ${
            activeTab === 'guides'
              ? 'border-blue-500 text-blue-600'
              : 'border-transparent text-gray-500 hover:text-gray-700 hover:border-gray-300'
          }`}
          data-tour-id="guides.tabs.guides"
        >
          Guides
          {guidesCount !== undefined && (
            <span className="ml-2 px-2 py-0.5 text-xs rounded-full bg-gray-100 text-gray-600">
              {guidesCount}
            </span>
          )}
        </button>
        <button
          onClick={() => onTabChange('assistants')}
          className={`py-3 text-sm font-medium border-b-2 transition-colors ${
            activeTab === 'assistants'
              ? 'border-blue-500 text-blue-600'
              : 'border-transparent text-gray-500 hover:text-gray-700 hover:border-gray-300'
          }`}
          data-tour-id="guides.tabs.assistants"
        >
          Assistants
          {assistantsCount !== undefined && (
            <span className="ml-2 px-2 py-0.5 text-xs rounded-full bg-gray-100 text-gray-600">
              {assistantsCount}
            </span>
          )}
        </button>
        {showSkillStore && (
        <button
          onClick={() => onTabChange('skillstore')}
          className={`py-3 text-sm font-medium border-b-2 transition-colors ${
            activeTab === 'skillstore'
              ? 'border-blue-500 text-blue-600'
              : 'border-transparent text-gray-500 hover:text-gray-700 hover:border-gray-300'
          }`}
          data-tour-id="guides.tabs.skillstore"
        >
          Skill store
        </button>
        )}
        {showApiEndpoints && (
          <button
            onClick={() => onTabChange('apiendpoints')}
            className={`py-3 text-sm font-medium border-b-2 transition-colors ${
              activeTab === 'apiendpoints'
                ? 'border-blue-500 text-blue-600'
                : 'border-transparent text-gray-500 hover:text-gray-700 hover:border-gray-300'
            }`}
            data-tour-id="guides.tabs.apiendpoints"
          >
            API Endpoints
          </button>
        )}
      </div>
    </div>
  );
}
