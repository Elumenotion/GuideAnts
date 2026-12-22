import { useEffect, useState } from 'react';
import { useParams, useSearchParams } from 'react-router';
import BaseEntityEditor from '../components/guides/editor/BaseEntityEditor';
import { api } from '../services/api';

/**
 * GuideEditor - Thin wrapper around BaseEntityEditor for editing guides.
 * 
 * A Guide is an Assistant with additional features:
 * - Home page markdown
 * - Crew members
 * - Export functionality
 */
export default function GuideEditor() {
  const { projectId, guideId, teamId } = useParams<{
    projectId?: string;
    guideId?: string;
    teamId?: string;
  }>();
  const [searchParams] = useSearchParams();

  // R4: in team context the environment scope choices are Team or the CURRENT
  // project - the ?projectId= the team surface passed on navigation, if any.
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

  return (
    <BaseEntityEditor
      entityType="guide"
      entityId={guideId}
      projectId={projectId}
      teamId={teamId}
      envProject={envProject}
    />
  );
}

