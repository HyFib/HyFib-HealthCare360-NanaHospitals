/**
 * A council registration with no expiry date is for life, and HR's note says so: "lifetime" or "for life". The same test as the
 * server's (CouncilRegistrations.SaysLifetime), so a note the form accepts is one the server accepts. A bare "life" does not
 * count ("wildlife", "life support").
 */
export const saysLifetime = (notes: string | null | undefined): boolean => /lifetime|for life/i.test(notes ?? '');
