import { describe, expect, it } from 'vitest';
import {
  AI_SETTINGS,
  BACKUP_OFFSITE_SETTINGS,
  buildSecretChanges,
  buildSettingChanges,
  checkTerminals,
  checkWorklistModalities,
  defaultScope,
  fieldId,
  INTEGRATION_SETTINGS,
  isFeatureSettingKey,
  isFieldVisible,
  isIpAddress,
  isLoopbackHost,
  isValidSettingKey,
  offsiteEndpointProblem,
  parseFieldValue,
  replaceFlagId,
  scopedSettings,
  secretFieldId,
  settingWarning,
  toFormValues,
  urlProblem,
  validateSettings,
  viewerLinkProblem,
  visibleNotices,
  WHATSAPP_WEB_SELECTOR_NAMES,
  whatsAppWebTimingsProblem,
  type FormValues,
  type SettingRow,
  type SettingsSpec,
} from './settingsForms';

const sms = INTEGRATION_SETTINGS.sms as SettingsSpec;
const email = INTEGRATION_SETTINGS.email as SettingsSpec;
const lab = INTEGRATION_SETTINGS.lab as SettingsSpec;
const FACILITY = '11111111-2222-4333-8444-555555555555';

const id = (key: string, path?: string) => fieldId({ key, path });

const storedSms = {
  'integrations.sms': {
    enabled: true,
    provider: 'msg91',
    senderId: 'NANAHS',
    dltEntityId: '1201159123456789012',
    msg91: {
      baseUrl: 'https://control.msg91.com',
      templateIds: { '1107160000000000001': '64f0c0ffee' },
      shortUrl: true,
    },
    webhookAllowedIps: ['10.0.0.5', '10.0.0.6'],
    somethingNewer: { keep: 'me' },
  },
};

describe('form ids', () => {
  it('are flat and unique per setting, secret and replace switch', () => {
    expect(id('integrations.sms', 'msg91.baseUrl')).toBe('integrations_sms_msg91_baseUrl');
    expect(id('ai.enabled')).toBe('ai_enabled');
    expect(secretFieldId({ key: 'integrations.sms.secret', prop: 'msg91AuthKey' })).toBe(
      'secret__integrations_sms_secret__msg91AuthKey',
    );
    expect(replaceFlagId('integrations.sms.secret')).toBe('replace__integrations_sms_secret');
    for (const spec of [...Object.values(INTEGRATION_SETTINGS), AI_SETTINGS]) {
      const ids = spec!.fields.map(fieldId);
      expect(new Set(ids).size).toBe(ids.length);
    }
  });
});

describe('stored settings → form', () => {
  it('shows stored values, maps as name = value lines and lists one per line', () => {
    const values = toFormValues(sms, storedSms);
    expect(values[id('integrations.sms', 'provider')]).toBe('msg91');
    expect(values[id('integrations.sms', 'msg91.templateIds')]).toBe('1107160000000000001 = 64f0c0ffee');
    expect(values[id('integrations.sms', 'webhookAllowedIps')]).toBe('10.0.0.5\n10.0.0.6');
    expect(values[id('integrations.sms', 'msg91.shortUrl')]).toBe(true);
    expect(values[id('integrations.sms', 'twilio.accountSid')]).toBe('');
  });

  it('starts secrets empty and Replace off: stored credentials are never shown', () => {
    const values = toFormValues(sms, storedSms);
    expect(values[secretFieldId({ key: 'integrations.sms.secret', prop: 'msg91AuthKey' })]).toBe('');
    expect(values[replaceFlagId('integrations.sms.secret')]).toBe(false);
  });

  it('shows the server defaults of switches and selects when nothing is stored', () => {
    const values = toFormValues(email, {});
    expect(values[id('integrations.email', 'useStartTls')]).toBe(true);
    expect(values[id('integrations.email', 'enabled')]).toBe(false);
    expect(values[id('integrations.email', 'port')]).toBeNull();
    expect(toFormValues(AI_SETTINGS, {})[id('ai.speech', 'provider')]).toBe('none');
  });

  it('matches a provider regardless of case', () => {
    expect(toFormValues(sms, { 'integrations.sms': { provider: 'MSG91' } })[id('integrations.sms', 'provider')]).toBe(
      'msg91',
    );
  });
});

describe('form → settings to save', () => {
  it('saves nothing when nothing changed, even with keys the form does not know', () => {
    expect(buildSettingChanges(sms, toFormValues(sms, storedSms), storedSms)).toEqual([]);
    expect(buildSettingChanges(email, toFormValues(email, {}), {})).toEqual([]);
    expect(buildSettingChanges(AI_SETTINGS, toFormValues(AI_SETTINGS, {}), {})).toEqual([]);
  });

  it('merges changes into the stored object and keeps unknown keys', () => {
    const values = {
      ...toFormValues(sms, storedSms),
      [id('integrations.sms', 'provider')]: 'twilio',
      [id('integrations.sms', 'twilio.accountSid')]: 'AC0123456789abcdef0123456789abcdef',
      [id('integrations.sms', 'senderId')]: '',
    };
    const [change, ...rest] = buildSettingChanges(sms, values, storedSms);
    expect(rest).toEqual([]);
    expect(change?.key).toBe('integrations.sms');
    expect(change?.value).toEqual({
      enabled: true,
      provider: 'twilio',
      dltEntityId: '1201159123456789012',
      msg91: {
        baseUrl: 'https://control.msg91.com',
        templateIds: { '1107160000000000001': '64f0c0ffee' },
        shortUrl: true,
      },
      twilio: { accountSid: 'AC0123456789abcdef0123456789abcdef' },
      webhookAllowedIps: ['10.0.0.5', '10.0.0.6'],
      somethingNewer: { keep: 'me' },
    });
  });

  it('writes an explicit change away from a default, but not the default itself', () => {
    const off = {
      ...toFormValues(email, {}),
      [id('integrations.email', 'useStartTls')]: false,
      [id('integrations.email', 'port')]: 25,
    };
    expect(buildSettingChanges(email, off, {})).toEqual([
      { key: 'integrations.email', value: { useStartTls: false, port: 25 } },
    ]);
  });

  it('writes plain AI settings as plain values, and clears them with null', () => {
    const on = { ...toFormValues(AI_SETTINGS, {}), [id('ai.enabled')]: true, [id('ai.limits', 'perUserPerHour')]: 30 };
    expect(buildSettingChanges(AI_SETTINGS, on, {})).toEqual([
      { key: 'ai.enabled', value: true },
      { key: 'ai.limits', value: { perUserPerHour: 30 } },
    ]);
    const stored = { 'ai.model': 'claude-opus-5-5' };
    const cleared = { ...toFormValues(AI_SETTINGS, stored), [id('ai.model')]: '' };
    expect(buildSettingChanges(AI_SETTINGS, cleared, stored)).toEqual([{ key: 'ai.model', value: null }]);
  });

  it('keeps a stored value it cannot parse instead of dropping it', () => {
    const pos = INTEGRATION_SETTINGS.pos as SettingsSpec;
    const stored = { 'integrations.pos': { enabled: true, provider: 'simulator', terminals: [{ id: 'OPD-1' }] } };
    const values = { ...toFormValues(pos, stored), [id('integrations.pos', 'terminals')]: '[ broken' };
    expect(buildSettingChanges(pos, values, stored)).toEqual([]);
  });

  it('leaves analyser connections to Lab setup instead of a JSON list', () => {
    expect(lab.fields.some((field) => field.key === 'integrations.lab.instruments')).toBe(false);
    expect(lab.intro).toContain('Lab setup');
  });
});

describe('checks', () => {
  it('accepts only safe addresses', () => {
    expect(urlProblem('https://control.msg91.com', true)).toBeNull();
    expect(urlProblem('http://192.168.1.20:9000', false)).toBeNull();
    expect(urlProblem('http://api.example.com', true)).toContain('https');
    expect(urlProblem('https://user:pass@api.example.com', true)).toContain('user name or password');
    expect(urlProblem('ftp://files.example.com', false)).toContain('http');
    expect(urlProblem('control.msg91.com', true)).toContain('https://');
  });

  it('parses numbers, lists, maps and JSON with plain messages', () => {
    const port = email.fields.find((field) => field.path === 'port')!;
    expect(parseFieldValue(port, 587)).toEqual({ ok: true, value: 587 });
    expect(parseFieldValue(port, 465)).toMatchObject({ ok: false, error: expect.stringContaining('587') });
    expect(parseFieldValue(port, 70_000)).toMatchObject({ ok: false });
    expect(parseFieldValue(port, null)).toEqual({ ok: true, value: undefined });

    const codes = INTEGRATION_SETTINGS.pos!.fields.find((field) => field.path === 'pendingResponseCodes')!;
    expect(parseFieldValue(codes, '1001\n1002, 1003')).toEqual({ ok: true, value: [1001, 1002, 1003] });
    expect(parseFieldValue(codes, '1001\nabc')).toMatchObject({ ok: false });

    const templates = sms.fields.find((field) => field.path === 'msg91.templateIds')!;
    expect(parseFieldValue(templates, 'a = b\n c=d ')).toEqual({ ok: true, value: { a: 'b', c: 'd' } });
    expect(parseFieldValue(templates, 'just text')).toMatchObject({
      ok: false,
      error: expect.stringContaining('name = value'),
    });

    const terminals = INTEGRATION_SETTINGS.pos!.fields.find((field) => field.path === 'terminals')!;
    expect(parseFieldValue(terminals, '{"id":"OPD-1"}')).toMatchObject({
      ok: false,
      error: expect.stringContaining('square brackets'),
    });
    expect(parseFieldValue(terminals, '[{"id":"OPD-1","name":"OPD counter"}]')).toMatchObject({ ok: true });
  });

  it('keeps the space in an API key prefix', () => {
    const prefix = sms.fields.find((field) => field.path === 'generic.apiKeyPrefix')!;
    expect(parseFieldValue(prefix, 'Bearer ')).toEqual({ ok: true, value: 'Bearer ' });
  });

  it('checks POS terminals', () => {
    expect(checkTerminals([{ id: 'OPD-1' }, { id: 'IPD_2', name: 'IP counter' }])).toBeNull();
    expect(checkTerminals([{ id: 'OPD 1' }])).toContain('Terminal 1');
    expect(checkTerminals([{ id: 'OPD-1' }, { id: 'OPD-1' }])).toContain('Two terminals');
  });

  it('checks only the fields on screen, and needs a provider when switched on', () => {
    const values = {
      ...toFormValues(sms, {}),
      [id('integrations.sms', 'enabled')]: true,
      [id('integrations.sms', 'twilio.baseUrl')]: 'not a url',
    };
    const errors = validateSettings(sms, values);
    expect(errors[id('integrations.sms', 'provider')]).toBe('Choose one.');
    // Twilio settings are hidden while no Twilio provider is chosen.
    expect(errors[id('integrations.sms', 'twilio.baseUrl')]).toBeUndefined();
    expect(
      validateSettings(sms, { ...values, [id('integrations.sms', 'provider')]: 'twilio' })[
        id('integrations.sms', 'twilio.baseUrl')
      ],
    ).toBeDefined();
  });
});

describe('secrets', () => {
  const key = 'integrations.sms.secret';

  it('replaces a secret key only when Replace is on, with what was typed', () => {
    const values = {
      ...toFormValues(sms, {}),
      [replaceFlagId(key)]: true,
      [secretFieldId({ key, prop: 'msg91AuthKey' })]: '  auth-123  ',
      [secretFieldId({ key, prop: 'webhookToken' })]: 'token-9',
    };
    expect(buildSecretChanges(sms, values)).toEqual([
      { key, value: { msg91AuthKey: 'auth-123', webhookToken: 'token-9' } },
    ]);
    expect(buildSecretChanges(sms, { ...values, [replaceFlagId(key)]: false })).toEqual([]);
  });

  it('asks for at least one credential when replacing', () => {
    const values = { ...toFormValues(sms, {}), [replaceFlagId(key)]: true };
    expect(validateSettings(sms, values)[secretFieldId({ key, prop: 'msg91AuthKey' })]).toContain(
      'at least one credential',
    );
  });
});

describe('scope', () => {
  const rows: SettingRow[] = [
    { key: 'integrations.sms', facilityId: null, value: { enabled: true, provider: 'msg91' }, hasValue: true },
    { key: 'integrations.sms.secret', facilityId: null, value: null, hasValue: true },
    { key: 'integrations.email', facilityId: FACILITY, value: { enabled: true, provider: 'smtp' }, hasValue: true },
  ];

  it('reads all-facility rows, or a facility’s own rows falling back to them', () => {
    expect(scopedSettings(rows, sms, 'global', FACILITY)).toEqual({
      stored: { 'integrations.sms': { enabled: true, provider: 'msg91' } },
      inherited: [],
      secretStatus: { 'integrations.sms.secret': 'set' },
    });
    expect(scopedSettings(rows, sms, 'facility', FACILITY)).toEqual({
      stored: { 'integrations.sms': { enabled: true, provider: 'msg91' } },
      inherited: ['integrations.sms'],
      secretStatus: { 'integrations.sms.secret': 'inherited' },
    });
    expect(scopedSettings(rows, email, 'global', FACILITY).stored).toEqual({});
    expect(scopedSettings(rows, email, 'facility', FACILITY).secretStatus).toEqual({
      'integrations.email.secret': 'not-set',
    });
  });

  it('opens on the facility only when it has its own settings', () => {
    expect(defaultScope(rows, sms, FACILITY)).toBe('global');
    expect(defaultScope(rows, email, FACILITY)).toBe('facility');
    expect(defaultScope(rows, email, null)).toBe('global');
    expect(
      defaultScope([{ key: 'integrations.lab', facilityId: FACILITY, value: {}, hasValue: true }], lab, FACILITY),
    ).toBe('global');
  });
});

describe('setting names', () => {
  it.each(['ui.idleLockMinutes', 'pharmacy.discount.max_percent', 'integrations.sms-backup', 'ai.enabled', 'portal'])(
    'accepts %s, as the server does',
    (key) => {
      expect(isValidSettingKey(key)).toBe(true);
    },
  );

  it.each(['', 'ui idle', 'ui/idle', 'ui.idle:x', 'राज्य.name', 'a'.repeat(129)])('refuses %j', (key) => {
    expect(isValidSettingKey(key)).toBe(false);
  });

  it('knows a feature switch by its prefix', () => {
    expect(isFeatureSettingKey('features.telehealth')).toBe(true);
    expect(isFeatureSettingKey('telehealth.earlyJoinMinutes')).toBe(false);
  });

  it('warns that Windows Hello unlock is only for computers where each person has their own Windows login', () => {
    const warning = settingWarning('ui.biometricUnlock');
    expect(warning).toMatch(/their own account/);
    expect(warning).toMatch(/share one Windows\s+login/);
    expect(settingWarning('ui.idleLockMinutes')).toBeNull();
  });

  it('warns that letting browsers administer leaves an administrator password as the only lock (SRS SEC-08)', () => {
    const warning = settingWarning('security.administrationRequiresDesktop');
    expect(warning).toMatch(/administration opens in any browser/);
    expect(warning).toMatch(/password is then enough/);
  });
});

describe('WhatsApp settings', () => {
  const whatsApp = INTEGRATION_SETTINGS.whatsapp as SettingsSpec;
  const WA = 'integrations.whatsapp';
  const parameters = id(WA, 'parameters');

  it('sends the whole message as one template parameter unless the templates take the placeholders, as the server does', () => {
    const select = whatsApp.fields.find((item) => fieldId(item) === parameters);
    expect(select?.options?.map((option) => option.value)).toEqual(['text', 'positional', 'named']);
    expect(toFormValues(whatsApp, {})[parameters]).toBe('text');
    expect(toFormValues(whatsApp, { [WA]: { parameters: 'Named' } })[parameters]).toBe('named');

    expect(buildSettingChanges(whatsApp, toFormValues(whatsApp, {}), {})).toEqual([]);
    const named = { ...toFormValues(whatsApp, {}), [parameters]: 'named' };
    expect(buildSettingChanges(whatsApp, named, {})).toEqual([{ key: WA, value: { parameters: 'named' } }]);
    expect(validateSettings(whatsApp, { ...named, [parameters]: 'numbered' })[parameters]).toBe(
      'Choose one of the options.',
    );
  });

  describe('WhatsApp Web (SRS WAW-02, WAW-04)', () => {
    const provider = id(WA, 'provider');
    const dailyCap = id(WA, 'web.dailyCap');
    const selectors = id(WA, 'web.selectors');
    const scan = id(WA, 'web.scanForOptOuts');
    const choosing = (choice: string): FormValues => ({ ...toFormValues(whatsApp, {}), [provider]: choice });
    const field = (fid: string) => whatsApp.fields.find((item) => fieldId(item) === fid)!;

    it('is offered beside the Cloud API, with its risks shown once it is chosen and not before', () => {
      expect(field(provider).options?.map((option) => option.value)).toEqual(['meta', 'whatsapp-web', 'simulator']);
      expect(field(provider).options?.[1]?.label).toMatch(/unofficial/i);

      expect(visibleNotices(whatsApp, choosing('meta'))).toEqual([]);
      const [notice] = visibleNotices(whatsApp, choosing('whatsapp-web'));
      expect(notice?.title).toMatch(/breaches WhatsApp’s terms of service/);
      expect(notice?.text).toMatch(/ban the hospital’s number/);
      expect(notice?.text).toMatch(/Cloud API remains the supported way/);
      expect(notice?.text).toMatch(/Nothing is sent until an administrator acknowledges/);
    });

    it('shows its pace and limits only while it is chosen, and the template settings only while it is not', () => {
      expect(isFieldVisible(field(dailyCap), choosing('meta'))).toBe(false);
      expect(isFieldVisible(field(dailyCap), choosing('whatsapp-web'))).toBe(true);
      expect(isFieldVisible(field(parameters), choosing('whatsapp-web'))).toBe(false);
      expect(isFieldVisible(field(parameters), choosing('meta'))).toBe(true);
      expect(isFieldVisible(field(parameters), choosing(''))).toBe(true);
    });

    it('saves the limits inside the WhatsApp settings, and leaves the server’s defaults unwritten', () => {
      const stored = { [WA]: { enabled: true, provider: 'meta', phoneNumberId: '123456789012' } };
      const values = { ...toFormValues(whatsApp, stored), [provider]: 'whatsapp-web', [dailyCap]: 120 };
      expect(values[scan]).toBe(true);

      expect(buildSettingChanges(whatsApp, values, stored)).toEqual([
        {
          key: WA,
          value: { enabled: true, provider: 'whatsapp-web', phoneNumberId: '123456789012', web: { dailyCap: 120 } },
        },
      ]);
      expect(validateSettings(whatsApp, { ...values, [dailyCap]: 5000 })[dailyCap]).toBe(
        'Enter a number from 1 to 1000.',
      );
    });

    it('takes selectors that replace the shipped ones only by their names, as text, with a version of their own', () => {
      const withSelectors = (json: string) =>
        validateSettings(whatsApp, { ...choosing('whatsapp-web'), [selectors]: json });

      expect(withSelectors('')[selectors]).toBeUndefined();
      expect(
        withSelectors('{ "version": "2027.01-local", "composeBox": "footer div[role=textbox]" }')[selectors],
      ).toBeUndefined();
      expect(withSelectors('{ "composeBox": "footer div[role=textbox]" }')[selectors]).toMatch(/"version" of your own/);
      expect(withSelectors('{ "version": "x", "composebox": "footer" }')[selectors]).toMatch(
        /not a WhatsApp Web selector/,
      );
      expect(withSelectors('{ "version": "x", "composeBox": 3 }')[selectors]).toMatch(/as text in quotes/);
      expect(withSelectors('[]')[selectors]).toMatch(/curly brackets/);
      expect(whatsAppWebTimingsProblem({ chatOpenSeconds: 15 })).toBeNull();
      expect(whatsAppWebTimingsProblem({ chatOpen: 15 })).toMatch(/not a WhatsApp Web timing/);
      expect(whatsAppWebTimingsProblem({ attachSeconds: 2.5 })).toMatch(/whole seconds/);
      expect(WHATSAPP_WEB_SELECTOR_NAMES).toContain('senderPattern');
    });
  });
});

describe('payment gateway settings', () => {
  const payment = INTEGRATION_SETTINGS.payment as SettingsSpec;
  const PAY = 'integrations.payment';
  const CASHFREE_SECRET = 'integrations.payment.cashfree.secret';
  const provider = id(PAY, 'provider');
  const clientId = id(PAY, 'cashfreeClientId');
  const visible = (values: FormValues) => payment.fields.filter((item) => isFieldVisible(item, values)).map(fieldId);
  const stored = {
    [PAY]: {
      enabled: true,
      provider: 'cashfree',
      cashfreeBaseUrl: 'https://sandbox.cashfree.com/pg',
      cashfreeClientId: 'TEST10182934a7c1f0',
      baseUrl: 'https://api.razorpay.com',
      keyId: 'rzp_test_1DP5mmOlF5G5ag',
    },
  };

  it('offers Cashfree beside Razorpay and shows only the chosen gateway’s account', () => {
    const select = payment.fields.find((item) => fieldId(item) === provider);
    expect(select?.options?.map((option) => option.value)).toEqual(['razorpay', 'cashfree', 'simulator']);

    const cashfree = visible(toFormValues(payment, stored));
    expect(cashfree).toEqual(
      expect.arrayContaining([id(PAY, 'cashfreeBaseUrl'), clientId, id(PAY, 'paymentLinkCallbackUrl')]),
    );
    expect(cashfree).not.toContain(id(PAY, 'keyId'));

    const razorpay = visible({ ...toFormValues(payment, stored), [provider]: 'razorpay' });
    expect(razorpay).toContain(id(PAY, 'keyId'));
    expect(razorpay).not.toContain(clientId);
  });

  it('keeps the other gateway’s account when new payments switch, so the payments it took can still be refunded', () => {
    const values = { ...toFormValues(payment, stored), [provider]: 'razorpay' };
    expect(validateSettings(payment, values)).toEqual({});
    expect(buildSettingChanges(payment, values, stored)).toEqual([
      { key: PAY, value: { ...stored[PAY], provider: 'razorpay' } },
    ]);
  });

  it('checks the Cashfree client id only while Cashfree is chosen', () => {
    const values = { ...toFormValues(payment, stored), [clientId]: 'not an id' };
    expect(validateSettings(payment, values)[clientId]).toBe('A Cashfree client id is letters and digits.');
    expect(validateSettings(payment, { ...values, [provider]: 'razorpay' })).toEqual({});
  });

  it('saves Cashfree’s client secret under a key of its own, so Razorpay’s credentials are never replaced with it', () => {
    const values = {
      ...toFormValues(payment, stored),
      [replaceFlagId(CASHFREE_SECRET)]: true,
      [secretFieldId({ key: CASHFREE_SECRET, prop: 'clientSecret' })]: ' cf-secret ',
    };
    expect(buildSecretChanges(payment, values)).toEqual([
      { key: CASHFREE_SECRET, value: { clientSecret: 'cf-secret' } },
    ]);
    expect(isValidSettingKey(CASHFREE_SECRET)).toBe(true);
  });
});

describe('off-site backup settings', () => {
  const spec = BACKUP_OFFSITE_SETTINGS;
  const enabled = id('backup.offsite', 'enabled');
  const endpoint = id('backup.offsite', 'endpoint');
  const field = (path: string) => spec.fields.find((item) => item.path === path)!;
  const on = { ...toFormValues(spec, {}), [enabled]: true };

  it('is one form for the whole hospital, off until turned on, with its access key kept secret', () => {
    expect(spec.globalOnly).toBe(true);
    expect(spec.prefix).toBe('backup.offsite');
    expect(toFormValues(spec, {})[enabled]).toBe(false);
    expect(spec.secrets.map((secret) => [secret.key, secret.prop])).toEqual([
      ['backup.offsite.secret', 'accessKeyId'],
      ['backup.offsite.secret', 'secretAccessKey'],
    ]);
    expect(spec.fields.filter((item) => isFieldVisible(item, toFormValues(spec, {}))).map(fieldId)).toEqual([enabled]);
  });

  it('needs the store, its region and the bucket once it is on, as the server does', () => {
    const errors = validateSettings(spec, on);
    expect(errors[endpoint]).toBe('Fill this in.');
    expect(errors[id('backup.offsite', 'region')]).toBe('Fill this in.');
    expect(errors[id('backup.offsite', 'bucket')]).toBe('Fill this in.');
    expect(
      validateSettings(spec, {
        ...on,
        [endpoint]: 'https://s3.ap-south-1.amazonaws.com',
        [id('backup.offsite', 'region')]: 'ap-south-1',
        [id('backup.offsite', 'bucket')]: 'nana-hc360-backups',
        [id('backup.offsite', 'prefix')]: 'hc360/',
      }),
    ).toEqual({});
  });

  it.each([
    ['http://s3.ap-south-1.amazonaws.com', 'https://'],
    ['https://s3.ap-south-1.amazonaws.com/nana-hc360-backups', 'address alone'],
    ['https://s3.ap-south-1.amazonaws.com/?X-Amz-Credential=AKIA', 'address alone'],
    ['https://AKIA:secret@s3.ap-south-1.amazonaws.com', 'user name or password'],
  ])('refuses the store address %s, as the server does', (address, problem) => {
    expect(parseFieldValue(field('endpoint'), address)).toMatchObject({
      ok: false,
      error: expect.stringContaining(problem),
    });
  });

  it.each([
    ['bucket', 'Nana_Backups'],
    ['bucket', 'ab'],
    ['region', 'AP-SOUTH-1'],
    ['prefix', '/hc360'],
    ['retainDays', -1],
    ['backfillDays', 400],
  ])('refuses %s %j', (path, value) => {
    expect(parseFieldValue(field(path), value)).toMatchObject({ ok: false });
  });

  it('saves the bucket as one backup.offsite setting, and the access key as a secret of its own', () => {
    const values = {
      ...on,
      [endpoint]: 'https://s3.ap-south-1.amazonaws.com',
      [id('backup.offsite', 'region')]: 'ap-south-1',
      [id('backup.offsite', 'bucket')]: 'nana-hc360-backups',
      [id('backup.offsite', 'retainDays')]: 35,
      [replaceFlagId('backup.offsite.secret')]: true,
      [secretFieldId({ key: 'backup.offsite.secret', prop: 'accessKeyId' })]: ' AKIAEXAMPLE ',
      [secretFieldId({ key: 'backup.offsite.secret', prop: 'secretAccessKey' })]: 'wJalrXUtnFEMI/K7MDENG',
    };
    expect(buildSettingChanges(spec, values, {})).toEqual([
      {
        key: 'backup.offsite',
        value: {
          enabled: true,
          endpoint: 'https://s3.ap-south-1.amazonaws.com',
          region: 'ap-south-1',
          bucket: 'nana-hc360-backups',
          retainDays: 35,
        },
      },
    ]);
    expect(buildSecretChanges(spec, values)).toEqual([
      { key: 'backup.offsite.secret', value: { accessKeyId: 'AKIAEXAMPLE', secretAccessKey: 'wJalrXUtnFEMI/K7MDENG' } },
    ]);
  });

  it('accepts an OCI or MinIO store addressed by path', () => {
    expect(offsiteEndpointProblem('https://nana.compat.objectstorage.ap-mumbai-1.oraclecloud.com')).toBeNull();
    expect(offsiteEndpointProblem('https://objects.hospital.in:9000/')).toBeNull();
    expect(parseFieldValue(field('pathStyle'), true)).toEqual({ ok: true, value: true });
  });
});

describe('AI settings', () => {
  const provider = id('ai.provider');
  const baseUrl = id('ai.openai', 'baseUrl');
  const model = id('ai.openai', 'model');
  const field = (key: string, path?: string) =>
    AI_SETTINGS.fields.find((item) => item.key === key && item.path === path)!;
  const visible = (values: FormValues) =>
    AI_SETTINGS.fields.filter((item) => isFieldVisible(item, values)).map(fieldId);
  const withServer = { ...toFormValues(AI_SETTINGS, {}), [provider]: 'openai' };

  it('offers Anthropic, the default, an OpenAI-compatible server or off, as the server does', () => {
    expect(field('ai.provider').options?.map((option) => option.value)).toEqual(['anthropic', 'openai', 'disabled']);
    expect(toFormValues(AI_SETTINGS, {})[provider]).toBe('anthropic');
    expect(toFormValues(AI_SETTINGS, { 'ai.provider': 'OpenAI' })[provider]).toBe('openai');
  });

  it('shows the chosen provider’s settings, and beside Anthropic the server that can run inside the hospital', () => {
    const anthropic = visible(toFormValues(AI_SETTINGS, {}));
    expect(anthropic).toEqual(expect.arrayContaining([id('ai.model'), id('ai.timeoutSeconds')]));
    expect(anthropic).toEqual(expect.arrayContaining([baseUrl, model, id('ai.openai', 'local')]));

    const server = visible(withServer);
    expect(server).toEqual(
      expect.arrayContaining([baseUrl, model, id('ai.openai', 'timeoutSeconds'), id('ai.openai', 'local')]),
    );
    expect(server).not.toContain(id('ai.model'));
    expect(server).not.toContain(id('ai.timeoutSeconds'));

    const off = visible({ ...toFormValues(AI_SETTINGS, {}), [provider]: 'disabled' });
    expect(off).not.toContain(baseUrl);
    expect(off).not.toContain(id('ai.model'));
  });

  it('needs no server beside Anthropic, and saves one set up as the model inside the hospital', () => {
    const anthropic = toFormValues(AI_SETTINGS, {});
    expect(validateSettings(AI_SETTINGS, anthropic)).toEqual({});

    const values = {
      ...anthropic,
      [baseUrl]: 'https://llm.hospital.lan/v1',
      [model]: 'local-model',
      [id('ai.openai', 'local')]: true,
    };
    expect(validateSettings(AI_SETTINGS, values)).toEqual({});
    expect(buildSettingChanges(AI_SETTINGS, values, {})).toEqual([
      { key: 'ai.openai', value: { baseUrl: 'https://llm.hospital.lan/v1', model: 'local-model', local: true } },
    ]);
  });

  it('keeps text from the cloud service until the facility’s agreement is recorded, and with no patient open', () => {
    const values = toFormValues(AI_SETTINGS, {});
    expect(values[id('ai.processingAgreement')]).toBe(false);
    expect(values[id('ai.cloudWithoutPatient')]).toBe(false);
    expect(field('ai.processingAgreement').hint).toContain('waits for a second administrator');
    expect(field('ai.cloudWithoutPatient').hint).toContain('waits for a second administrator');

    const allowed = { ...values, [id('ai.processingAgreement')]: true, [id('ai.cloudWithoutPatient')]: true };
    expect(buildSettingChanges(AI_SETTINGS, allowed, {})).toEqual([
      { key: 'ai.processingAgreement', value: true },
      { key: 'ai.cloudWithoutPatient', value: true },
    ]);
  });

  it('needs the server’s address and model once it is switched on as the model inside the hospital beside Anthropic', () => {
    // Without them the server would keep a model inside the hospital that can take nothing, and refuse the text it should take.
    const local = { ...toFormValues(AI_SETTINGS, {}), [id('ai.openai', 'local')]: true };
    const errors = validateSettings(AI_SETTINGS, local);
    expect(errors[baseUrl]).toBe('Fill this in.');
    expect(errors[model]).toBe('Fill this in.');
    expect(
      validateSettings(AI_SETTINGS, { ...local, [baseUrl]: 'https://llm.hospital.lan/v1', [model]: 'local-model' }),
    ).toEqual({});
  });

  it('needs the server’s address and model once it is chosen', () => {
    const errors = validateSettings(AI_SETTINGS, withServer);
    expect(errors[baseUrl]).toBe('Fill this in.');
    expect(errors[model]).toBe('Fill this in.');
    expect(
      validateSettings(AI_SETTINGS, {
        ...withServer,
        [baseUrl]: 'https://llm.hospital.lan/v1',
        [model]: 'local-model',
      }),
    ).toEqual({});
  });

  it.each([
    'https://llm.hospital.lan/v1',
    'https://res.openai.azure.com/openai/v1',
    'http://localhost:8000/v1',
    'http://127.0.0.1:11434/v1',
    'http://[::1]:8080/v1',
  ])('accepts the server address %s, as the server does', (address) => {
    expect(parseFieldValue(field('ai.openai', 'baseUrl'), address)).toEqual({ ok: true, value: address });
  });

  it.each([
    ['http://llm.hospital.lan/v1', 'https://'],
    ['http://192.168.1.20:8000/v1', 'http://localhost'],
    ['https://user:secret@llm.hospital.lan/v1', 'user name or password'],
    ['https://llm.hospital.lan/v1?api-key=secret', '? or #'],
    ['https://llm.hospital.lan/v1#models', '? or #'],
    ['llm.hospital.lan/v1', 'https://'],
  ])('refuses the server address %s, as the server does', (address, problem) => {
    expect(parseFieldValue(field('ai.openai', 'baseUrl'), address)).toMatchObject({
      ok: false,
      error: expect.stringContaining(problem),
    });
  });

  it.each(['local-model', 'Org/Model-7B-Instruct', 'model:8b', 'ward_notes.v2'])(
    'accepts the model name %s',
    (name) => {
      expect(parseFieldValue(field('ai.openai', 'model'), ` ${name} `)).toEqual({ ok: true, value: name });
    },
  );

  it.each(['two words', '-leading-dash', 'a'.repeat(129)])('refuses the model name %j', (name) => {
    expect(parseFieldValue(field('ai.openai', 'model'), name)).toMatchObject({ ok: false });
  });

  it('saves the server as one ai.openai setting, and its key as a secret of its own', () => {
    const values = {
      ...withServer,
      [id('ai.enabled')]: true,
      [baseUrl]: 'http://localhost:8000/v1',
      [model]: 'local-model',
      [id('ai.openai', 'timeoutSeconds')]: 240,
      [replaceFlagId('ai.openai.secret')]: true,
      [secretFieldId({ key: 'ai.openai.secret', prop: 'apiKey' })]: ' server-key ',
    };
    expect(buildSettingChanges(AI_SETTINGS, values, {})).toEqual([
      { key: 'ai.enabled', value: true },
      { key: 'ai.provider', value: 'openai' },
      { key: 'ai.openai', value: { baseUrl: 'http://localhost:8000/v1', model: 'local-model', timeoutSeconds: 240 } },
    ]);
    expect(buildSecretChanges(AI_SETTINGS, values)).toEqual([
      { key: 'ai.openai.secret', value: { apiKey: 'server-key' } },
    ]);
  });

  it('allows plain http only to the computer that makes the call', () => {
    expect(['localhost', 'LOCALHOST', '127.0.0.1', '127.10.20.30', '[::1]'].every(isLoopbackHost)).toBe(true);
    expect(['localhost.example.com', '10.0.0.5', '1270.0.0.1', 'llm.hospital.lan'].some(isLoopbackHost)).toBe(false);
    expect(urlProblem('http://localhost:8000/v1', true)).toContain('https');
    expect(urlProblem('http://localhost:8000/v1', true, true)).toBeNull();
  });

  it('lets the speech server run on the HC360 server itself too', () => {
    const url = field('ai.speech', 'url');
    expect(parseFieldValue(url, 'http://localhost:8000/v1/audio/transcriptions')).toMatchObject({ ok: true });
    expect(parseFieldValue(url, 'http://stt.lan:8000/v1/audio/transcriptions')).toMatchObject({ ok: false });
  });
});

describe('modality worklist and PACS settings', () => {
  const mwl = INTEGRATION_SETTINGS.mwl as SettingsSpec;
  const ct = { aeTitle: 'CT1', name: 'CT scanner', allowedIps: ['10.0.5.31'], facility: 'NH', modalities: ['CT'] };

  it('is one form for all facilities, off until turned on', () => {
    expect(mwl.globalOnly).toBe(true);
    expect(mwl.prefix).toBe('integrations.mwl');
    expect(mwl.secrets).toEqual([]);
    expect(toFormValues(mwl, {})[id('integrations.mwl', 'enabled')]).toBe(false);
  });

  it('accepts modalities with their address and kinds of study', () => {
    expect(
      checkWorklistModalities([
        ct,
        { aeTitle: 'DR_ROOM 1', allowedIps: ['10.0.5.40', 'fe80::1'], modalities: ['dx', 'XR'] },
      ]),
    ).toBeNull();
  });

  it('says what a modality entry lacks', () => {
    expect(checkWorklistModalities([{ ...ct, aeTitle: 'THIS_TITLE_IS_TOO_LONG' }])).toContain('aeTitle');
    expect(checkWorklistModalities([{ ...ct, allowedIps: [] }])).toContain('allowedIps');
    expect(checkWorklistModalities([{ ...ct, allowedIps: ['scanner.local'] }])).toContain('allowedIps');
    expect(checkWorklistModalities([{ ...ct, modalities: ['NM'] }])).toContain('CR or DX');
    expect(checkWorklistModalities([{ ...ct, facility: 7 }])).toContain('facility code');
    expect(checkWorklistModalities([ct, { ...ct, aeTitle: 'ct1' }])).toContain('Two modalities');
  });

  it('checks the listen address and the server AE title', () => {
    expect(isIpAddress('0.0.0.0')).toBe(true);
    expect(isIpAddress('10.0.5.256')).toBe(false);
    expect(isIpAddress('::')).toBe(true);
    expect(isIpAddress('hc360-srv')).toBe(false);
    const values = { ...toFormValues(mwl, {}), [id('integrations.mwl', 'aeTitle')]: 'HC360 MWL\\X' };
    expect(validateSettings(mwl, values)[id('integrations.mwl', 'aeTitle')]).toContain('AE title');
  });

  it('wants a viewer link that names the study', () => {
    expect(viewerLinkProblem('https://pacs.local/ohif/viewer?StudyInstanceUIDs={studyUid}')).toBeNull();
    expect(viewerLinkProblem('https://pacs.local/view?acc={accession}')).toBeNull();
    expect(viewerLinkProblem('https://pacs.local/home')).toContain('{studyUid} or {accession}');
    expect(viewerLinkProblem('javascript:alert(1)//{studyUid}')).toContain('http');
  });

  it('keeps the image and sending addresses with the DICOMweb settings', () => {
    const pacs = INTEGRATION_SETTINGS.pacs as SettingsSpec;
    const wado = pacs.fields.find((field) => field.path === 'wadoUrl');
    expect(wado?.kind).toBe('url');
    expect(parseFieldValue(wado!, 'http://pacs.local/wado-rs')).toEqual({
      ok: true,
      value: 'http://pacs.local/wado-rs',
    });
    const stow = pacs.fields.find((field) => field.path === 'stowUrl');
    expect(stow?.kind).toBe('url');
    expect(stow?.when).toBeDefined();
    expect(parseFieldValue(stow!, 'http://dcm4chee:8080/dcm4chee-arc/aets/DCM4CHEE/rs')).toEqual({
      ok: true,
      value: 'http://dcm4chee:8080/dcm4chee-arc/aets/DCM4CHEE/rs',
    });
  });
});

describe('Aadhaar authentication settings', () => {
  const aadhaar = INTEGRATION_SETTINGS.aadhaar as SettingsSpec;
  const uidai = (patch: Record<string, string>) => ({
    ...toFormValues(aadhaar, {}),
    [id('integrations.aadhaar', 'enabled')]: true,
    [id('integrations.aadhaar', 'provider')]: 'uidai',
    ...Object.fromEntries(Object.entries(patch).map(([path, value]) => [id('integrations.aadhaar', path), value])),
  });

  it('is off until turned on, and keeps the licence keys and the signing certificate secret', () => {
    expect(toFormValues(aadhaar, {})[id('integrations.aadhaar', 'enabled')]).toBe(false);
    expect(aadhaar.secrets.map((secret) => secret.prop)).toEqual([
      'licenceKey',
      'asaLicenceKey',
      'signingCertificate',
      'signingCertificatePassword',
    ]);
    expect(aadhaar.secrets.every((secret) => secret.key === 'integrations.aadhaar.secret')).toBe(true);
  });

  it('wants the ASA’s https address and both AUA codes for UIDAI, as the server does', () => {
    const problems = validateSettings(aadhaar, uidai({}));
    expect(problems[id('integrations.aadhaar', 'authUrl')]).toBeDefined();
    expect(problems[id('integrations.aadhaar', 'auaCode')]).toBeDefined();
    expect(problems[id('integrations.aadhaar', 'subAuaCode')]).toBeDefined();

    const plain = validateSettings(
      aadhaar,
      uidai({
        authUrl: 'http://asa.example.in/2.5/{ac}/{uid0}/{uid1}/{asalk}',
        auaCode: 'HC00 01',
        subAuaCode: 'NANA01',
      }),
    );
    expect(plain[id('integrations.aadhaar', 'authUrl')]).toBeDefined();
    expect(plain[id('integrations.aadhaar', 'auaCode')]).toBe('Up to 10 letters or digits, as the ASA gives it.');

    const ready = validateSettings(
      aadhaar,
      uidai({
        authUrl: 'https://asa.example.in/2.5/{ac}/{uid0}/{uid1}/{asalk}',
        auaCode: 'HC0000001',
        subAuaCode: 'NANA01',
      }),
    );
    expect(ready).toEqual({});
  });

  it('asks the readers only for what UIDAI takes', () => {
    const environment = aadhaar.fields.find((field) => field.path === 'environment')!;
    expect(environment.options?.map((option) => option.value)).toEqual(['P', 'PP', 'S']);
    const data = aadhaar.fields.find((field) => field.path === 'fingerData')!;
    expect(data.options?.map((option) => option.value)).toEqual(['FMR,FIR', 'FMR', 'FIR']);
    const fingers = aadhaar.fields.find((field) => field.path === 'fingerCount')!;
    expect(parseFieldValue(fingers, '3').ok).toBe(false);
    const wait = aadhaar.fields.find((field) => field.path === 'captureTimeoutSeconds')!;
    expect(parseFieldValue(wait, '90').ok).toBe(false);
    const tid = aadhaar.fields.find((field) => field.path === 'registeredDeviceTid')!;
    expect(parseFieldValue(tid, 'registered').ok).toBe(true);
    expect(parseFieldValue(tid, 'reg-1').ok).toBe(false);
  });

  it('takes UIDAI’s certificate only as a whole PEM certificate', () => {
    const certificate = aadhaar.fields.find((field) => field.path === 'uidaiCertificate')!;
    expect(parseFieldValue(certificate, '-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----\n').ok).toBe(
      true,
    );
    expect(parseFieldValue(certificate, 'MIIB').ok).toBe(false);
  });
});
