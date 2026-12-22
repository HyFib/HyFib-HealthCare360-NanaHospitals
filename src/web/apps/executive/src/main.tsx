import { configureAuth, createHc360QueryClient } from '@hc360/core';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClientProvider } from '@tanstack/react-query';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { clientType } from '@/lib/api';
import { gatewayFetch } from '@/lib/gateway';
import { App } from './App';
import './styles.css';

// Signs in on this address alone (the executive dashboard's): its refresh cookie is its own, and the server gives its
// sessions nothing but the dashboard.
configureAuth({ clientType, fetch: gatewayFetch });

const queryClient = createHc360QueryClient();

const root = document.getElementById('root');
if (!root) {
  throw new Error('Root element missing');
}

createRoot(root).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>
        <App />
      </Hc360ThemeProvider>
    </QueryClientProvider>
  </StrictMode>,
);
