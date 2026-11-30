// Says what a storyboard needs of the training server beyond the recorded morning, for run-on-server.sh. Today there
// is one such need: `server: { enforceMfa: true }` in a storyboard prints "mfa", and its run starts the server asking
// for two-step verification, as the hospital's server does (the video that teaches the authenticator code). Any other
// storyboard prints nothing: the training server leaves the code off so that the other roles' videos can sign in.
//
//   node training/pipeline/story-server.mjs training/storyboards/<id>.mjs

import { pathToFileURL } from 'node:url';

const story = (await import(pathToFileURL(process.argv[2]).href)).default;
if (story.server?.enforceMfa) console.log('mfa');
