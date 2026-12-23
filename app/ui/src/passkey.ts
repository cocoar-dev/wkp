import { auth } from './api/client';

/** Whether this browser can use passkeys. All others get a code by e-mail. */
export const canUsePasskeys = typeof PublicKeyCredential !== 'undefined' && 'parseRequestOptionsFromJSON' in PublicKeyCredential;

/** No passkey was used: cancelled, too late, or there is none. Browsers do not say which. */
export class NoPasskey extends Error {}

const STORED = 'wkp.passkey';

/** Whether a passkey was used in this browser before, or its user does not want one now. */
export const passkeyHere = (): 'used' | 'later' | null => localStorage.getItem(STORED) as 'used' | 'later' | null;
export const rememberPasskey = (state: 'used' | 'later'): void => localStorage.setItem(STORED, state);

async function ask<T extends AuthenticationResponseJSON | RegistrationResponseJSON>(question: Promise<Credential | null>): Promise<T> {
  try {
    const credential = await question;
    if (credential) return (credential as PublicKeyCredential).toJSON() as T;
  } catch (error) {
    if (!(error instanceof DOMException && ['NotAllowedError', 'AbortError'].includes(error.name))) throw error;
  }
  throw new NoPasskey();
}

export async function signInWithPasskey(): Promise<void> {
  const { ceremonyId, options } = await auth.beginPasskey();
  const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(options);
  await auth.redeemPasskey(ceremonyId, await ask(navigator.credentials.get({ publicKey })));
  rememberPasskey('used');
}

/** Sets up a passkey for the person who is signed in. A device that has one already is fine as it is. */
export async function setUpPasskey(): Promise<void> {
  const { ceremonyId, options } = await auth.beginNewPasskey();
  const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(options);
  try {
    await auth.addPasskey(ceremonyId, await ask(navigator.credentials.create({ publicKey })));
  } catch (error) {
    if (!(error instanceof DOMException && error.name === 'InvalidStateError')) throw error;
  }
  rememberPasskey('used');
}
