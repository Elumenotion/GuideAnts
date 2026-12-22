import { useEffect, useMemo, useState } from 'react';
import { api } from '../services/api';
import type { ProjectDetailsDto } from '../types/project';

export interface ProjectOwnerGates {
  /** Project userRole === 'Owner' (server-populated, live per request). */
  isProjectOwner: boolean;
  /** Caller is team Owner of the project's team. */
  isTeamOwner: boolean;
  /** Staffing gate: project Owner or team Owner (mirrors AuthorizeStaffingAsync). */
  canManageProjectMembers: boolean;
  /** Project Owner alone: Job Schedule, Guide Authorization, host mounts. */
  canManageProjectSurfaces: boolean;
  /** Team Guides link audience: team Owner only (Q3 - no Admin bypass into team surfaces). */
  canAccessTeamGuides: boolean;
}

/**
 * Per-project owner gates (P7/FR-8). The project DTO's userRole is the
 * authority for project surfaces; the team role is resolved from one
 * api.teams.me() fetch (the TeamGuidesDashboard pattern). Client gating is
 * UX only — the server remains authoritative.
 */
export function useProjectOwnerGates(project: ProjectDetailsDto | null | undefined): ProjectOwnerGates {
  const [teamRoles, setTeamRoles] = useState<Record<string, string>>({});

  useEffect(() => {
    let cancelled = false;
    api.teams
      .me()
      .then((teams) => {
        if (!cancelled) {
          setTeamRoles(Object.fromEntries(teams.map((team) => [team.teamId, team.teamRole ?? ''])));
        }
      })
      .catch(() => {
        if (!cancelled) {
          setTeamRoles({});
        }
      });
    return () => {
      cancelled = true;
    };
  }, []);

  return useMemo(() => {
    const isProjectOwner = project?.userRole === 'Owner';
    const isTeamOwner = !!project?.teamId && teamRoles[project.teamId] === 'Owner';
    return {
      isProjectOwner,
      isTeamOwner,
      canManageProjectMembers: isProjectOwner || isTeamOwner,
      canManageProjectSurfaces: isProjectOwner,
      // Q3: global Admins are NOT team members - the Admin bypass is removed.
      // Admins keep global scope only (the /guides surface); team surfaces require
      // a TeamMembership Owner row.
      canAccessTeamGuides: isTeamOwner,
    };
  }, [project?.userRole, project?.teamId, teamRoles]);
}
