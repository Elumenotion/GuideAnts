import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router';
import { api } from '../../../../services/api';
import { useLoadErrorToast } from '../../../../features/notifications/errorToasts';
import { formatLimitDisplay } from '../toolLimits/toolLimitDisplay';

interface CrewMemberLimitsRowProps {
  teamId?: string;
  projectId?: string;
  assistantId: string;
  assistantName: string;
  initialMaxToolCallsPerTurn?: number | null;
}

export function CrewMemberLimitsRow({
  teamId,
  projectId,
  assistantId,
  assistantName,
  initialMaxToolCallsPerTurn,
}: CrewMemberLimitsRowProps) {
  const navigate = useNavigate();
  const showLoadError = useLoadErrorToast();
  const [loading, setLoading] = useState(initialMaxToolCallsPerTurn === undefined);
  const [maxToolCallsPerTurn, setMaxToolCallsPerTurn] = useState<number | null | undefined>(
    initialMaxToolCallsPerTurn,
  );

  useEffect(() => {
    if (initialMaxToolCallsPerTurn !== undefined) {
      setMaxToolCallsPerTurn(initialMaxToolCallsPerTurn);
      setLoading(false);
      return;
    }

    let cancelled = false;
    setLoading(true);

    const loadLimits = async () => {
      try {
        const details = teamId
          ? await api.teamGuides.assistants.get(teamId, assistantId)
          : await api.guides.assistants.get(assistantId, projectId ?? undefined);
        if (!cancelled) {
          setMaxToolCallsPerTurn(details.maxToolCallsPerTurn ?? null);
        }
      } catch (error) {
        if (!cancelled) {
          console.error('Failed to load crew member tool limits:', error);
          showLoadError('CrewMemberLimitsRow:crewToolLimits', "Couldn't load crew tool limits", error);
          setMaxToolCallsPerTurn(null);
        }
      } finally {
        if (!cancelled) {
          setLoading(false);
        }
      }
    };

    void loadLimits();

    return () => {
      cancelled = true;
    };
  }, [assistantId, teamId, projectId, initialMaxToolCallsPerTurn, showLoadError]);

  const handleEditLimits = () => {
    navigate(projectId ? `/projects/${projectId}/guides/assistant/${assistantId}?tab=tools&toolsSubTab=global` : `/guides/assistant/${assistantId}?tab=tools&toolsSubTab=global`);
  };

  return (
    <div className="mt-2 flex flex-col gap-1 sm:flex-row sm:items-center sm:justify-between">
      <p className="text-xs text-gray-600">
        Max tools per response:{' '}
        {loading ? (
          <span className="text-gray-500">Loading…</span>
        ) : (
          <span className="font-medium text-gray-800">{formatLimitDisplay(maxToolCallsPerTurn)}</span>
        )}
      </p>
      <button
        type="button"
        onClick={handleEditLimits}
        className="text-xs text-blue-600 hover:text-blue-800 self-start sm:self-auto focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-blue-600"
        aria-label={`Edit tool limits for ${assistantName}`}
      >
        Edit limits
      </button>
    </div>
  );
}
