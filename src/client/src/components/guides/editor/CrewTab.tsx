import { GuideCrewManager } from '../guideEditor/GuideCrewManager';

interface CrewTabProps {
  projectId?: string;
  selectedAssistantIds: string[];
  crewMemberLimitById: Record<string, number | null | undefined>;
  crewMemberInvocationLimits: Record<string, number | undefined>;
  crewMemberExcludeTurnContext: Record<string, boolean>;
  onChange: (ids: string[]) => void;
  onInvocationLimitChange: (assistantId: string, value: number | undefined) => void;
  onExcludeTurnContextChange: (assistantId: string, value: boolean) => void;
  onDirtyChange?: () => void;
}

export function CrewTab({
  projectId,
  selectedAssistantIds,
  crewMemberLimitById,
  crewMemberInvocationLimits,
  crewMemberExcludeTurnContext,
  onChange,
  onInvocationLimitChange,
  onExcludeTurnContextChange,
  onDirtyChange,
}: CrewTabProps) {
  return (
    <GuideCrewManager
      projectId={projectId}
      selectedAssistantIds={selectedAssistantIds}
      crewMemberLimitById={crewMemberLimitById}
      crewMemberInvocationLimits={crewMemberInvocationLimits}
      crewMemberExcludeTurnContext={crewMemberExcludeTurnContext}
      onChange={onChange}
      onInvocationLimitChange={onInvocationLimitChange}
      onExcludeTurnContextChange={onExcludeTurnContextChange}
      onDirtyChange={onDirtyChange}
    />
  );
}

