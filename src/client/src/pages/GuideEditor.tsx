import { useParams } from 'react-router';
import BaseEntityEditor from '../components/guides/editor/BaseEntityEditor';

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

  return (
    <BaseEntityEditor
      entityType="guide"
      entityId={guideId}
      projectId={projectId}
      teamId={teamId}
    />
  );
}

