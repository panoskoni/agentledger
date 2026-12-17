import LogoutIcon from '@mui/icons-material/Logout';
import ReceiptLongIcon from '@mui/icons-material/ReceiptLong';
import AppBar from '@mui/material/AppBar';
import Avatar from '@mui/material/Avatar';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Container from '@mui/material/Container';
import Divider from '@mui/material/Divider';
import Link from '@mui/material/Link';
import ListItemIcon from '@mui/material/ListItemIcon';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import Toolbar from '@mui/material/Toolbar';
import Typography from '@mui/material/Typography';
import { useEffect, useId, useRef, useState } from 'react';
import { NavLink, Outlet, Link as RouterLink, useLocation } from 'react-router';

import { signIn, signOut } from '../api/bffClient';
import type { Session } from '../api/types';
import { useCaller } from '../hooks/queries';
import { useSession } from '../hooks/session';
import { SignInAgain } from './SignInAgain';

/** The frame of every page: the app bar with the navigation and the user menu, and the content. */
export function AppLayout() {
  const session = useSession();
  // The navigation stays when a session ends, like the page under it.
  const user = session.data?.user ?? null;
  const caller = useCaller(user !== null);
  const canApprove = caller.data?.canApprove ?? false;
  const mainRef = useRef<HTMLElement>(null);
  const { pathname } = useLocation();
  const lastPath = useRef(pathname);

  // Moves the focus to the new page, so keyboard and screen reader users start at its top. The
  // previous path is compared, not a first-run flag, because StrictMode runs the effect twice.
  useEffect(() => {
    if (lastPath.current === pathname) {
      return;
    }

    lastPath.current = pathname;
    mainRef.current?.focus();
  }, [pathname]);

  return (
    <Box sx={{ minHeight: '100vh', display: 'flex', flexDirection: 'column' }}>
      <Link
        href="#main"
        sx={{
          position: 'absolute',
          left: 8,
          top: -48,
          zIndex: 2000,
          px: 2,
          py: 1,
          bgcolor: 'background.paper',
          borderRadius: 1,
          '&:focus': { top: 8 },
        }}
      >
        Skip to content
      </Link>
      <AppBar position="sticky">
        <Toolbar component="nav" aria-label="Main" sx={{ gap: 1, flexWrap: 'wrap' }}>
          <Button
            component={RouterLink}
            to="/"
            color="inherit"
            startIcon={<ReceiptLongIcon color="primary" aria-hidden />}
            sx={{ fontSize: '1.05rem', mr: 2 }}
          >
            AgentLedger Refunds
          </Button>
          {user && (
            <>
              <NavButton to="/refunds">My refunds</NavButton>
              {canApprove && <NavButton to="/approvals">Approvals</NavButton>}
            </>
          )}
          <Box sx={{ flexGrow: 1 }} />
          {/* An unreadable sign-in state still offers the sign-in, rather than an empty corner. */}
          {user &&
            (session.data?.signedIn ? (
              <UserMenu user={user} />
            ) : (
              <SignInAgain variant="contained" />
            ))}
          {!user && !session.isPending && (
            <Button variant="contained" onClick={() => signIn('/refunds')}>
              Sign in
            </Button>
          )}
        </Toolbar>
      </AppBar>
      <Container
        component="main"
        id="main"
        ref={mainRef}
        tabIndex={-1}
        maxWidth="lg"
        sx={{ flexGrow: 1, py: { xs: 3, md: 5 }, outline: 'none' }}
      >
        <Outlet />
      </Container>
      <Box component="footer" sx={{ py: 3, textAlign: 'center' }}>
        <Typography variant="body2" color="text.secondary">
          AgentLedger sample portal. Every step of a refund is journaled, so a crash never pays
          twice.
        </Typography>
      </Box>
    </Box>
  );
}

function NavButton({ to, children }: { to: string; children: string }) {
  return (
    <Button
      component={NavLink}
      to={to}
      color="inherit"
      sx={{
        color: 'text.secondary',
        '&[aria-current="page"]': { color: 'primary.main', bgcolor: 'action.selected' },
      }}
    >
      {children}
    </Button>
  );
}

function UserMenu({ user }: { user: Session }) {
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  const menuId = useId();
  const buttonId = useId();
  const open = anchor !== null;

  return (
    <>
      <Button
        id={buttonId}
        color="inherit"
        aria-haspopup="menu"
        aria-controls={open ? menuId : undefined}
        aria-expanded={open}
        onClick={(event) => setAnchor(event.currentTarget)}
        startIcon={
          <Avatar
            aria-hidden
            sx={{ width: 28, height: 28, bgcolor: 'primary.main', fontSize: '0.9rem' }}
          >
            {user.name.charAt(0).toUpperCase()}
          </Avatar>
        }
      >
        {user.name}
      </Button>
      <Menu
        id={menuId}
        anchorEl={anchor}
        open={open}
        onClose={() => setAnchor(null)}
        anchorOrigin={{ vertical: 'bottom', horizontal: 'right' }}
        transformOrigin={{ vertical: 'top', horizontal: 'right' }}
        slotProps={{ list: { 'aria-labelledby': buttonId } }}
      >
        <Box sx={{ px: 2, py: 1 }}>
          <Typography sx={{ fontWeight: 600 }}>{user.name}</Typography>
          {user.email && (
            <Typography variant="body2" color="text.secondary">
              {user.email}
            </Typography>
          )}
        </Box>
        <Divider />
        <MenuItem onClick={() => signOut(user.logoutUrl)}>
          <ListItemIcon>
            <LogoutIcon fontSize="small" />
          </ListItemIcon>
          Sign out
        </MenuItem>
      </Menu>
    </>
  );
}
