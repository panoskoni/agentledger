import { act, render } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import { createMemoryRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';

import { AppProviders } from '../AppProviders';
import { createQueryClient } from '../queryClient';
import { routes as appRoutes } from '../routes';

/** Renders the whole app at a path, with a fresh cache and no retries, so failures show at once. */
export function renderAt(path: string, routes = appRoutes) {
  const client = createQueryClient({ retry: false });
  const router = createMemoryRouter(routes, { initialEntries: [path] });
  const user = userEvent.setup();
  const view = render(
    <AppProviders client={client}>
      <RouterProvider router={router} />
    </AppProviders>,
  );

  return { ...view, router, user };
}

/** The user comes back to the tab of the app, for example from the tab they signed in on. */
export async function returnToTheTab() {
  await act(async () => {
    window.dispatchEvent(new Event('visibilitychange'));
    await Promise.resolve();
  });
}
