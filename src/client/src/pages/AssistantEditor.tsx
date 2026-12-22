import { useEffect, useState } from 'react';
import { useParams, useSearchParams } from 'react-router';
import BaseEntityEditor from '../components/guides/editor/BaseEntityEditor';
import { api } from '../services/api';

/**
 * AssistantEditor - Thin wrapper around BaseEntityEditor for editing assistants.
 * 
 * An Assistant is a specialized agent that can be:
 * - Used as a crew member in guides
 * - Configured with specific tools, files, and instructions
 * - Shared across multiple guides
 * 
 * Unlike Guides, Assistants do not have:
 * - Home page markdown
 * - Their own crew
 * - Export functionality
 */
export default function AssistantEditor() {
  const { projectId, assistantId, teamId } = useParams<{
    projectId?: string;
    assistantId?: string;
    teamId?: string;
  }>();
  const [searchParams] = useSearchParams();

  // R4: Team or the CURRENT project - the ?projectId= from the team surface.
  const envProjectId = teamId ? (searchParams.get('projectId') ?? undefined) : undefined;
  const [envProject, setEnvProject] = useState<{ id: string; title: string } | null>(null);
  useEffect(() => {
    if (!envProjectId) { setEnvProject(null); return; }
    let cancelled = false;
    api.projects.getProject(envProjectId)
      .then((p) => { if (!cancelled) setEnvProject({ id: p.id, title: p.title }); })
      .catch(() => { if (!cancelled) setEnvProject(null); });
    return () => { cancelled = true; };
  }, [envProjectId]);

  // Global (no-project) assistant editor: env form manages the assistant default
  // environment; save routes by ProjectId presence on the server.
  return (
    <BaseEntityEditor
      entityType="assistant"
      entityId={assistantId}
      projectId={projectId}
      teamId={teamId}
      envProject={envProject}
    />
  );
}