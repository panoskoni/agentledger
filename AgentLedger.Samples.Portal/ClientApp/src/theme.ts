import { createTheme } from '@mui/material/styles';

// One calm accent on a light, quiet surface; the status colours carry the meaning.
const accent = '#1f5f8b';

/** The MUI theme of the portal. */
export const theme = createTheme({
  palette: {
    mode: 'light',
    primary: { main: accent },
    // The status chips are outlined, so the main colour is small text on white or on the page
    // background; each one reaches 4.5:1 on both. The MUI defaults of warning and info do not.
    success: { main: '#2e7d32' },
    error: { main: '#c62828' },
    warning: { main: '#8a4b00' },
    info: { main: '#01579b' },
    background: { default: '#f5f7f9', paper: '#ffffff' },
    text: { primary: '#1c2430', secondary: '#526070' },
  },
  shape: { borderRadius: 10 },
  typography: {
    fontFamily: [
      'system-ui',
      '-apple-system',
      '"Segoe UI"',
      'Roboto',
      '"Helvetica Neue"',
      'Arial',
      'sans-serif',
    ].join(','),
    h1: { fontSize: '2rem', fontWeight: 600, letterSpacing: '-0.01em' },
    h2: { fontSize: '1.25rem', fontWeight: 600 },
    h3: { fontSize: '1.05rem', fontWeight: 600 },
    button: { textTransform: 'none', fontWeight: 600 },
  },
  components: {
    MuiAppBar: {
      defaultProps: { elevation: 0, color: 'inherit' },
      styleOverrides: { root: { borderBottom: '1px solid #e2e7ec' } },
    },
    MuiPaper: {
      defaultProps: { elevation: 0 },
      styleOverrides: { outlined: { borderColor: '#e2e7ec' } },
    },
    MuiCard: {
      defaultProps: { variant: 'outlined' },
    },
    MuiButtonBase: {
      styleOverrides: {
        // A visible ring for keyboard users, on top of the ripple.
        root: {
          '&.Mui-focusVisible': { outline: `3px solid ${accent}55`, outlineOffset: 2 },
        },
      },
    },
    MuiLink: {
      defaultProps: { underline: 'hover' },
    },
  },
});
