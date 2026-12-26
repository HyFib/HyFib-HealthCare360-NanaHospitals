/** Permission names the camp records use (server: PharmacyPermissions). */
export const CAMP_RECORDS_PERMISSIONS = {
  /** Record the people seen at a camp: the administration, unless the hospital decides otherwise. It opens nobody already saved. */
  enter: 'camps.records.enter',
  /** See, search, correct and upload from Excel everyone recorded: the administration, unless the hospital decides otherwise. */
  manage: 'camps.records.manage',
} as const;
