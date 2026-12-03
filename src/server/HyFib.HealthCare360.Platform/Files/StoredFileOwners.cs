namespace HyFib.HealthCare360.Platform.Files;

/// <summary>A patient whose record names a stored file, and what the file is to them, as the audit trail says it ("photo").</summary>
public sealed record StoredFileOwner(Guid PatientId, string What);

/// <summary>
/// Finds the patient a stored file belongs to when the file does not say so itself (<see cref="StoredFile.PatientId"/> is
/// null): a patient's photo is uploaded before the patient is registered, and only the patient's record names it. The module
/// that keeps such a reference implements this (found in the modules' assemblies, as approval actions are); the file
/// endpoints then open the file under that patient's rules, as any document of the patient (EHR-07), and record the
/// opening in the patient's access log. With none implemented, a file that names no patient is anyone's who may read files.
/// </summary>
public interface IStoredFileOwner
{
    /// <summary>The patient whose record names <paramref name="fileId"/>, or null when no record of this module does.</summary>
    Task<StoredFileOwner?> OwnerOfAsync(Guid fileId, CancellationToken cancellationToken);
}
