// The demo's Worker when the training portal runs on a computer of HyFib's own (node/README.md) rather than on
// Cloudflare: /training and /training/* go, as they came, to that computer through its Cloudflare Tunnel, at the address
// in the variable TRAINING_ORIGIN; everything else is the demo's static files. The portal on that computer answers as
// if it were here (it takes https://hc360.hyfib.com as its address), so cookies, links and the same-site check hold.
//
// Deployed by the Demo site workflow (scripts/deploy-config.mjs), with https://training-origin.hyfib.com, or the address in
// the repository variable TRAINING_ORIGIN.

const OFFLINE = `<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Training is offline</title><body style="font:16px/1.5 system-ui,sans-serif;max-width:36rem;margin:15vh auto;padding:0 1rem">
<h1 style="font-size:1.5rem">HC360 training is offline for a moment</h1>
<p>The training portal could not be reached. Please try again in a few minutes. If it stays offline, tell the IT help desk.</p>`;

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname !== '/training' && !url.pathname.startsWith('/training/')) return env.ASSETS.fetch(request);

    const target = new URL(url.pathname + url.search, env.TRAINING_ORIGIN);
    let response;
    try {
      response = await fetch(new Request(target, request), { redirect: 'manual' });
    } catch {
      response = null;
    }
    // 502-504, and Cloudflare's 530 when the tunnel has no connector: the computer is off or the portal is stopped.
    if (!response || [502, 503, 504, 530].includes(response.status)) {
      return new Response(OFFLINE, {
        status: 503,
        headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', 'Retry-After': '120' },
      });
    }
    return response;
  },
};
