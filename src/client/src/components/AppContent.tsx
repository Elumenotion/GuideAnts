import { Routes, Route } from 'react-router';
import NewProject from '../pages/NewProject';
import EditProject from '../pages/EditProject';
import EditNotebook from '../pages/EditNotebook';
import ProjectDetails from '../pages/ProjectDetails';
import NotebookDetails from '../pages/NotebookDetails';
import Projects from '../pages/Projects';
import Conversations from '../pages/Conversations';
import { ProjectProvider } from '../contexts/ProjectContext';
import { useParams } from 'react-router';
import Home from '../pages/Home';
import Usage from '../pages/Usage';
import Terms from '@/pages/Terms';
import Privacy from '@/pages/Privacy';
import GuidesDashboard from '../pages/GuidesDashboard';
import GuideEditor from '../pages/GuideEditor';
import GlobalGuides from '../pages/GlobalGuides';
import AssistantEditor from '../pages/AssistantEditor';
import PublicGuide from '../pages/PublicGuide';
import GuideUsagePage from '../pages/GuideUsagePage';
import FilePreviewPage from '../pages/FilePreviewPage';
import Settings from '../pages/Settings';
import SystemGuidesWorkspace from '../pages/SystemGuidesWorkspace';
import Login from '../pages/Login';
import Register from '../pages/Register';
import Pending from '../pages/Pending';
import ChangePassword from '../pages/ChangePassword';
import OAuthCallback from '../pages/OAuthCallback';
import CliAuthorize from '../pages/CliAuthorize';
import NotFoundPage from '../pages/NotFound';
import { ProtectedRoute } from './ProtectedRoute';

function ProjectProviderWrapper({ children }: { children: React.ReactNode }) {
  const { projectId } = useParams<{ projectId: string }>();
  return (
    <ProjectProvider projectId={projectId}>
      {children}
    </ProjectProvider>
  );
}

const AppContent = () => {
  const withProjectProvider = (component: React.ReactNode) => (
    <ProjectProviderWrapper>
      {component}
    </ProjectProviderWrapper>
  );

  const withProtection = (component: React.ReactNode) => (
    <ProtectedRoute>
      {component}
    </ProtectedRoute>
  );
  const withAdminProtection = (component: React.ReactNode, adminFallbackPath = '/') => (
    <ProtectedRoute requireAdmin adminFallbackPath={adminFallbackPath}>
      {component}
    </ProtectedRoute>
  );
  const withEditorProtection = (component: React.ReactNode) => (
    <ProtectedRoute requireEditor>
      {component}
    </ProtectedRoute>
  );

  return (
    <Routes>
      <Route path="/login" element={<Login />} />
      <Route path="/register" element={<Register />} />
      <Route path="/oauth/callback" element={<OAuthCallback />} />
      <Route path="/redirect" element={<OAuthCallback />} />
      <Route path="/terms" element={<Terms />} />
      <Route path="/privacy" element={<Privacy />} />
      <Route path="/public/:friendlyName" element={<PublicGuide />} />
      <Route path="/pending" element={withProtection(<Pending />)} />
      <Route path="/change-password" element={withProtection(<ChangePassword />)} />

      <Route path="/" element={withProtection(<Home />)} />
      <Route path="/projects" element={withProtection(<Projects />)} />
      <Route path="/conversations" element={withProtection(<Conversations />)} />
      <Route path="/usage" element={withProtection(<Usage />)} />
      <Route path="/cli/authorize" element={withProtection(<CliAuthorize />)} />
      <Route path="/settings" element={withProtection(<Settings />)} />
      <Route
        path="/settings/system-guides"
        element={withAdminProtection(<SystemGuidesWorkspace />, '/settings')}
      />
      <Route path="/new-project" element={withEditorProtection(<NewProject />)} />
      <Route path="/projects/:projectId" element={withProtection(withProjectProvider(<ProjectDetails />))} />
      <Route path="/projects/:projectId/edit" element={withEditorProtection(withProjectProvider(<EditProject />))} />
      <Route path="/projects/:projectId/notebooks/:notebookId" element={withProtection(withProjectProvider(<NotebookDetails />))} />
      <Route path="/projects/:projectId/notebooks/:notebookId/edit" element={withEditorProtection(withProjectProvider(<EditNotebook />))} />
      <Route path="/projects/:projectId/notebooks/:notebookId/files/preview" element={withProtection(withProjectProvider(<FilePreviewPage />))} />
      // Global (all-projects) guide routes: editor manages the guide default
      // environment (inherited by all projects); usage covers every project.
      <Route path="guides" element={withAdminProtection(<GlobalGuides />)} />
      <Route path="guides/guide/new" element={withAdminProtection(<GuideEditor />)} />
      <Route path="guides/guide/:guideId" element={withAdminProtection(<GuideEditor />)} />
      <Route path="guides/guide/:guideId/usage" element={withAdminProtection(<GuideUsagePage />)} />
      <Route path="guides/assistant/new" element={withAdminProtection(<AssistantEditor />)} />
      <Route path="guides/assistant/:assistantId" element={withAdminProtection(<AssistantEditor />)} />
      <Route path="guides/assistant/:assistantId/usage" element={withAdminProtection(<GuideUsagePage />)} />

      {/* Team-scoped guide routes: approved users only (ProtectedRoute). The
          surface renders the SAME builder component as the project route
          (R7), in the team's context; the server guard returns 404 for
          non-owners. Editor/usage deep links below are unchanged. */}
      <Route path="teams/:teamId/guides" element={withProtection(<GuidesDashboard />)} />
      <Route path="teams/:teamId/guides/guide/new" element={withProtection(<GuideEditor />)} />
      <Route path="teams/:teamId/guides/guide/:guideId" element={withProtection(<GuideEditor />)} />
      <Route path="teams/:teamId/guides/assistant/new" element={withProtection(<AssistantEditor />)} />
      <Route path="teams/:teamId/guides/assistant/:assistantId" element={withProtection(<AssistantEditor />)} />
      <Route path="teams/:teamId/guides/guide/:guideId/usage" element={withProtection(<GuideUsagePage />)} />
      <Route path="teams/:teamId/guides/assistant/:assistantId/usage" element={withProtection(<GuideUsagePage />)} />

      <Route path="/projects/:projectId/guides" element={withProtection(withProjectProvider(<GuidesDashboard />))} />
      <Route path="/projects/:projectId/guides/guide/new" element={withAdminProtection(withProjectProvider(<GuideEditor />))} />
      <Route path="/projects/:projectId/guides/guide/:guideId" element={withAdminProtection(withProjectProvider(<GuideEditor />))} />
      <Route path="/projects/:projectId/guides/guide/:guideId/usage" element={withProtection(withProjectProvider(<GuideUsagePage />))} />
      <Route path="/projects/:projectId/guides/assistant/:assistantId/usage" element={withProtection(withProjectProvider(<GuideUsagePage />))} />
      <Route path="/projects/:projectId/guides/assistant/new" element={withAdminProtection(withProjectProvider(<AssistantEditor />))} />
      <Route path="/projects/:projectId/guides/assistant/:assistantId" element={withAdminProtection(withProjectProvider(<AssistantEditor />))} />
      <Route path="*" element={<NotFoundPage />} />
    </Routes>
  );
};

export default AppContent;
