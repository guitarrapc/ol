using Ol.Core.Spdx;

namespace Ol.Core.PackageManagers;

/// <summary>
/// Recognizes the PyPI license classifiers that name a license family without saying which license in
/// it applies.
/// </summary>
/// <remarks>
/// The license family classifier contract in spdx.md. The set is PEP 639's appendix quoted rather than derived, so
/// nothing here maps a classifier to an identifier; the "or later" forms of AGPLv3, GPLv2, GPLv3 and LGPLv3 are
/// absent because the appendix calls those unambiguous. Matching is exact: the vocabulary is closed and frozen.
/// </remarks>
public static class PyPiLicenseClassifier
{
    /// <summary>The identifiers that do not contradict each classifier, in the form <see cref="SpdxExpressionRelation.NamesAny"/> reads.</summary>
    /// <remarks>
    /// The table is Ol's own, because PEP 639 publishes none. It is used only to recognize that a classifier repeats a
    /// license stated beside it, and never to resolve one. A classifier without a version or variant stands for every
    /// identifier of its family, and an "or later" one also for the deprecated identifier without a suffix, which
    /// publishers write for either. One that names no license contradicts none. One that is absent is never a repetition.
    /// </remarks>
    private static readonly (byte[] Classifier, byte[] Identifiers)[] Repetitions =
    [
        ("License :: OSI Approved :: Academic Free License (AFL)"u8.ToArray(), "AFL-*"u8.ToArray()),
        ("License :: OSI Approved :: Apache Software License"u8.ToArray(), "Apache-*"u8.ToArray()),
        ("License :: OSI Approved :: Apple Public Source License"u8.ToArray(), "APSL-*"u8.ToArray()),
        ("License :: OSI Approved :: Artistic License"u8.ToArray(), "Artistic-*"u8.ToArray()),
        ("License :: OSI Approved :: BSD License"u8.ToArray(), "BSD-* 0BSD"u8.ToArray()),
        ("License :: OSI Approved :: Blue Oak Model License (BlueOak-1.0.0)"u8.ToArray(), "BlueOak-1.0.0"u8.ToArray()),
        ("License :: OSI Approved :: Boost Software License 1.0 (BSL-1.0)"u8.ToArray(), "BSL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: CEA CNRS Inria Logiciel Libre License, version 2.1 (CeCILL-2.1)"u8.ToArray(), "CECILL-2.1"u8.ToArray()),
        ("License :: OSI Approved :: CMU License (MIT-CMU)"u8.ToArray(), "MIT-CMU"u8.ToArray()),
        ("License :: OSI Approved :: Common Development and Distribution License 1.0 (CDDL-1.0)"u8.ToArray(), "CDDL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: Eclipse Public License 1.0 (EPL-1.0)"u8.ToArray(), "EPL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: Eclipse Public License 2.0 (EPL-2.0)"u8.ToArray(), "EPL-2.0"u8.ToArray()),
        ("License :: OSI Approved :: Educational Community License, Version 2.0 (ECL-2.0)"u8.ToArray(), "ECL-2.0"u8.ToArray()),
        ("License :: OSI Approved :: European Union Public Licence 1.0 (EUPL 1.0)"u8.ToArray(), "EUPL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: European Union Public Licence 1.1 (EUPL 1.1)"u8.ToArray(), "EUPL-1.1"u8.ToArray()),
        ("License :: OSI Approved :: European Union Public Licence 1.2 (EUPL 1.2)"u8.ToArray(), "EUPL-1.2"u8.ToArray()),
        ("License :: OSI Approved :: GNU Affero General Public License v3"u8.ToArray(), "AGPL-3.0*"u8.ToArray()),
        ("License :: OSI Approved :: GNU Affero General Public License v3 or later (AGPLv3+)"u8.ToArray(), "AGPL-3.0-or-later AGPL-3.0"u8.ToArray()),
        ("License :: OSI Approved :: GNU Free Documentation License (FDL)"u8.ToArray(), "GFDL-*"u8.ToArray()),
        ("License :: OSI Approved :: GNU General Public License (GPL)"u8.ToArray(), "GPL-*"u8.ToArray()),
        ("License :: OSI Approved :: GNU General Public License v2 (GPLv2)"u8.ToArray(), "GPL-2.0*"u8.ToArray()),
        ("License :: OSI Approved :: GNU General Public License v2 or later (GPLv2+)"u8.ToArray(), "GPL-2.0-or-later GPL-2.0+ GPL-2.0"u8.ToArray()),
        ("License :: OSI Approved :: GNU General Public License v3 (GPLv3)"u8.ToArray(), "GPL-3.0*"u8.ToArray()),
        ("License :: OSI Approved :: GNU General Public License v3 or later (GPLv3+)"u8.ToArray(), "GPL-3.0-or-later GPL-3.0+ GPL-3.0"u8.ToArray()),
        ("License :: OSI Approved :: GNU Lesser General Public License v2 (LGPLv2)"u8.ToArray(), "LGPL-2.0* LGPL-2.1*"u8.ToArray()),
        ("License :: OSI Approved :: GNU Lesser General Public License v2 or later (LGPLv2+)"u8.ToArray(), "LGPL-2.0-or-later LGPL-2.0+ LGPL-2.0 LGPL-2.1-or-later LGPL-2.1+ LGPL-2.1"u8.ToArray()),
        ("License :: OSI Approved :: GNU Lesser General Public License v3 (LGPLv3)"u8.ToArray(), "LGPL-3.0*"u8.ToArray()),
        ("License :: OSI Approved :: GNU Lesser General Public License v3 or later (LGPLv3+)"u8.ToArray(), "LGPL-3.0-or-later LGPL-3.0+ LGPL-3.0"u8.ToArray()),
        ("License :: OSI Approved :: GNU Library or Lesser General Public License (LGPL)"u8.ToArray(), "LGPL-*"u8.ToArray()),
        ("License :: OSI Approved :: Historical Permission Notice and Disclaimer (HPND)"u8.ToArray(), "HPND"u8.ToArray()),
        ("License :: OSI Approved :: ISC License (ISCL)"u8.ToArray(), "ISC"u8.ToArray()),
        ("License :: OSI Approved :: MIT License"u8.ToArray(), "MIT"u8.ToArray()),
        ("License :: OSI Approved :: MIT No Attribution License (MIT-0)"u8.ToArray(), "MIT-0"u8.ToArray()),
        ("License :: OSI Approved :: Mozilla Public License 1.0 (MPL)"u8.ToArray(), "MPL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: Mozilla Public License 1.1 (MPL 1.1)"u8.ToArray(), "MPL-1.1"u8.ToArray()),
        ("License :: OSI Approved :: Mozilla Public License 2.0 (MPL 2.0)"u8.ToArray(), "MPL-2.0 MPL-2.0-no-copyleft-exception"u8.ToArray()),
        ("License :: OSI Approved :: Mulan Permissive Software License v2 (MulanPSL-2.0)"u8.ToArray(), "MulanPSL-2.0"u8.ToArray()),
        ("License :: OSI Approved :: Open Software License 3.0 (OSL-3.0)"u8.ToArray(), "OSL-3.0"u8.ToArray()),
        ("License :: OSI Approved :: PostgreSQL License"u8.ToArray(), "PostgreSQL"u8.ToArray()),
        ("License :: OSI Approved :: Python Software Foundation License"u8.ToArray(), "PSF-2.0 Python-2.0 Python-2.0.1"u8.ToArray()),
        ("License :: OSI Approved :: SIL Open Font License 1.1 (OFL-1.1)"u8.ToArray(), "OFL-1.1*"u8.ToArray()),
        ("License :: OSI Approved :: The Unlicense (Unlicense)"u8.ToArray(), "Unlicense"u8.ToArray()),
        ("License :: OSI Approved :: Universal Permissive License (UPL)"u8.ToArray(), "UPL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: University of Illinois/NCSA Open Source License"u8.ToArray(), "NCSA"u8.ToArray()),
        ("License :: OSI Approved :: W3C License"u8.ToArray(), "W3C*"u8.ToArray()),
        ("License :: OSI Approved :: Zero-Clause BSD (0BSD)"u8.ToArray(), "0BSD"u8.ToArray()),
        ("License :: OSI Approved :: Zope Public License"u8.ToArray(), "ZPL-*"u8.ToArray()),
        ("License :: OSI Approved :: zlib/libpng License"u8.ToArray(), "Zlib libpng*"u8.ToArray()),
        ("License :: CC0 1.0 Universal (CC0 1.0) Public Domain Dedication"u8.ToArray(), "CC0-1.0"u8.ToArray()),
        ("License :: Public Domain"u8.ToArray(), "CC0-1.0 Unlicense"u8.ToArray()),
        ("License :: OSI Approved"u8.ToArray(), "*"u8.ToArray()),
        ("License :: DFSG approved"u8.ToArray(), "*"u8.ToArray()),
    ];

    /// <summary>Reports whether a value is a PyPI license classifier.</summary>
    public static bool IsClassifier(ReadOnlySpan<byte> value) => value.StartsWith("License :: "u8);

    /// <summary>Reports whether a classifier states nothing beyond a license that <paramref name="expression"/> names.</summary>
    /// <param name="classifier">The declared value, as UTF-8.</param>
    /// <param name="expression">The normalized SPDX expression.</param>
    /// <remarks>
    /// An SBOM generator can write the classifiers of a Python package beside its license field, as two spellings of
    /// one declaration: <c>requests</c> has <c>Apache-2.0</c> and <c>License :: OSI Approved :: Apache Software License</c>.
    /// </remarks>
    public static bool IsNamedBy(ReadOnlySpan<byte> classifier, ReadOnlySpan<byte> expression)
    {
        if (!IsClassifier(classifier)) return false;
        foreach (var (known, identifiers) in Repetitions)
        {
            if (classifier.SequenceEqual(known)) return SpdxExpressionRelation.NamesAny(expression, identifiers);
        }

        return false;
    }


    /// <summary>
    /// Reports whether a value is a PyPI license classifier that names a family rather than a license.
    /// </summary>
    /// <param name="value">The declared value, as UTF-8.</param>
    /// <returns><see langword="true"/> when PEP 639 excludes this classifier from inference.</returns>
    public static bool IsNotSpecific(ReadOnlySpan<byte> value)
    {
        // Ordered as the appendix lists them. Every entry was verified to exist verbatim in the PyPI
        // classifier vocabulary; a typo here would silently stop explaining one of them.
        if (!value.StartsWith("License :: OSI Approved :: "u8))
        {
            return false;
        }

        var family = value["License :: OSI Approved :: ".Length..];
        return family.SequenceEqual("Academic Free License (AFL)"u8)
            || family.SequenceEqual("Apache Software License"u8)
            || family.SequenceEqual("Apple Public Source License"u8)
            || family.SequenceEqual("Artistic License"u8)
            || family.SequenceEqual("BSD License"u8)
            || family.SequenceEqual("GNU Affero General Public License v3"u8)
            || family.SequenceEqual("GNU Free Documentation License (FDL)"u8)
            || family.SequenceEqual("GNU General Public License (GPL)"u8)
            || family.SequenceEqual("GNU General Public License v2 (GPLv2)"u8)
            || family.SequenceEqual("GNU General Public License v3 (GPLv3)"u8)
            || family.SequenceEqual("GNU Lesser General Public License v2 (LGPLv2)"u8)
            || family.SequenceEqual("GNU Lesser General Public License v2 or later (LGPLv2+)"u8)
            || family.SequenceEqual("GNU Lesser General Public License v3 (LGPLv3)"u8)
            || family.SequenceEqual("GNU Library or Lesser General Public License (LGPL)"u8);
    }
}
