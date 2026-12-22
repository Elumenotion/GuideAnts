export type TeamRole = 'Owner' | 'Contributor' | 'Reader';

export type ProjectRole = 'Owner' | 'Contributor' | 'Reader';

export interface TeamSummaryDto {
  teamId: string;
  name: string;
  memberCount: number;
  projectCount: number;
  createdByUserId: string;
  created: string;
}

export interface TeamMemberSummaryDto {
  userId: string;
  name: string;
  email: string;
  globalRole: import('./user').AppRole;
  isActive: boolean;
  teamRole: TeamRole;
  projectRoles: Record<string, ProjectRole>;
}

export interface TeamProjectSummaryDto {
  projectId: string;
  title: string;
  deleted: boolean;
}

export interface TeamDetailDto {
  teamId: string;
  name: string;
  createdByUserId: string;
  created: string;
  projectCount: number;
  members: TeamMemberSummaryDto[];
  projects: TeamProjectSummaryDto[];
}

export interface TeamReadDto {
  teamId: string;
  name: string;
  teamRole: TeamRole | null;
  memberCount: number;
  projectCount: number;
}

export interface TeamSharingDto {
  teamId: string;
  name: string;
  teamRole: TeamRole | null;
  members: TeamMemberSummaryDto[];
  projects: TeamProjectSummaryDto[];
}
