using BenchmarkDotNet.Attributes;
using Ol.Core;
using Ol.Core.Licensing;
using Ol.Core.Spdx;

[MemoryDiagnoser]
public class LicensePolicyBenchmark
{
    private const int ComponentCount = 1_024;
    private readonly LicenseAllowPolicy policy;
    private readonly ScanComponent[] allowed;
    private readonly ScanComponent[] mixedExpressions;
    private readonly ScanComponent[] violations;
    private readonly ScanComponent[] unresolved;
    private readonly ScanComponent[] documented;
    private readonly LicensePolicyViolation[] documentedViolations;
    private readonly LicenseBaseline allowedDocuments;

    public LicensePolicyBenchmark()
    {
        var spdx = new SpdxLicenseIndex(["MIT", "Apache-2.0", "GPL-3.0-only"], []);
        LicenseAllowPolicy.TryCreate(["MIT", "Apache-2.0"], spdx, out policy!, out _);
        allowed = new ScanComponent[ComponentCount];
        mixedExpressions = new ScanComponent[ComponentCount];
        violations = new ScanComponent[ComponentCount];
        unresolved = new ScanComponent[ComponentCount];
        documented = new ScanComponent[ComponentCount];
        for (var i = 0; i < ComponentCount; i++)
        {
            allowed[i] = CreateComponent("MIT", LicenseStatus.Matched);
            mixedExpressions[i] = CreateComponent(i % 2 == 0 ? "MIT AND Apache-2.0" : "GPL-3.0-only OR MIT", LicenseStatus.Matched);
            violations[i] = CreateComponent("GPL-3.0-only", LicenseStatus.Matched);
            unresolved[i] = CreateComponent(default, LicenseStatus.Unknown);
            documented[i] = CreateDocumentedComponent();
        }

        var hash = new string('a', 64);
        LicenseBaseline.TryCreateDocuments(documented, policy, [hash], [], out var documents, out _);
        allowedDocuments = LicenseBaseline.FromEntries([], documents);
        documentedViolations = policy.Evaluate(documented);
    }

    [Benchmark(Baseline = true)]
    public int AllAllowed() => policy.Evaluate(allowed).Length;

    [Benchmark]
    public int MixedExpressions() => policy.Evaluate(mixedExpressions).Length;

    [Benchmark]
    public int AllViolations() => policy.Evaluate(violations).Length;

    [Benchmark]
    public int AllUnresolved() => policy.Evaluate(unresolved).Length;

    [Benchmark]
    public int AllAllowedByDocument() => policy.Evaluate(documented, allowedDocuments, out _).Length;

    [Benchmark]
    public int ReviewAllowedDocuments() => LicenseDocumentReview.Create(documented, [], policy, allowedDocuments).AllowedComponentCount;

    [Benchmark]
    public int ReviewDocumentsNotAllowed() => LicenseDocumentReview.Create(documented, documentedViolations, policy, null).NotAllowed.Length;

    private static ScanComponent CreateDocumentedComponent()
        => new("example", "1.0.0", default, "nuget", DependencyType.Transitive, LicenseStatus.Unknown, "pkg:nuget/example@1.0.0", default,
            new LicenseCandidate(LicenseCandidateSource.NuGetRegistry, LicenseCandidateKind.Location, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
                new LicenseEvidence(LicenseEvidenceKind.PackageRegistry, DeclaredReference: new DeclaredLicenseReference(DeclaredLicenseReferenceKind.Location, "https://example.com/license"))),
            [new LicenseCandidate(LicenseCandidateSource.PackageArtifact, LicenseCandidateKind.License, default, default, LicenseStatus.Unknown, false, LicenseCandidateWarnings.None,
                new LicenseEvidence(LicenseEvidenceKind.PackageArtifact, PackageArtifact: new PackageArtifactEvidence("pkg:nuget/example@1.0.0", "license.txt", new string('a', 64), PackageArtifactEvidence.UnclassifiedMatcherId, "benchmark")))]);

    private static ScanComponent CreateComponent(Utf8Slice license, LicenseStatus status)
        => new("example", "1.0.0", license, "npm", DependencyType.Transitive, status, "pkg:npm/example@1.0.0", default, default, []);
}
