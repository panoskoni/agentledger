import type { RouteObject } from 'react-router';

import { AppLayout } from './components/AppLayout';
import { RequireSession } from './components/RequireSession';
import { ApprovalsPage } from './pages/ApprovalsPage';
import { LandingPage } from './pages/LandingPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { RefundDetailsPage } from './pages/RefundDetailsPage';
import { RefundsPage } from './pages/RefundsPage';

/** The pages of the portal; the BFF serves index.html for every one of them. */
export const routes: RouteObject[] = [
  {
    element: <AppLayout />,
    children: [
      { index: true, element: <LandingPage /> },
      {
        element: <RequireSession />,
        children: [
          { path: 'refunds', element: <RefundsPage /> },
          { path: 'refunds/:runId', element: <RefundDetailsPage /> },
          { path: 'approvals', element: <ApprovalsPage /> },
        ],
      },
      { path: '*', element: <NotFoundPage /> },
    ],
  },
];
