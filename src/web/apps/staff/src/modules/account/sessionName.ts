/** What a session is signed in on, for the list of signed-in devices: the enrolled computer's name, or the app. */
export function sessionName(session: { clientType: string; deviceName: string | null }): string {
  if (session.deviceName) {
    return session.deviceName;
  }
  switch (session.clientType) {
    case 'desktop':
      return 'HC360 Desktop';
    case 'executive':
      // Its address is on the internet: a person should see at once that one of these is not theirs.
      return 'Executive dashboard (over the internet)';
    default:
      return 'Web browser';
  }
}
