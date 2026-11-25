/**
 * Determine whether the UI can offer entry writes to an admin, project owner,
 * Creator, or Contributor. The server still authorizes each write.
 */
export function hasEntryWriteAccess(user, project, participants = []) {
  return Boolean(user && project && ((user.roleCode || user.roleName) === 'Admin' || project.ownerId === user.id || participants.some(p => p.userId === user.id && ['Creator', 'Contributor'].includes(p.projectRoleName))));
}
