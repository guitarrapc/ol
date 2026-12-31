using System.Text;
using Ol.Core.PackageManagers;
using Ol.Core.Spdx;

namespace Ol.Core.Licensing;

/// <summary>
/// Recognizes a value Ol cannot read as another spelling of a license that is stated beside it.
/// </summary>
/// <remarks>
/// The license repetition contract in spdx.md. An SBOM can write one declaration several times: <c>requests</c> has
/// <c>Apache-2.0</c> and <c>License :: OSI Approved :: Apache Software License</c>. Both tables are Ol's own, because
/// no authority publishes them. They are used only to compare a value with a license another claim states, and never to
/// resolve one. A value absent from them is never a repetition. An identifier that ends in <c>*</c> stands for every
/// identifier that starts with it. An "or later" value also stands for the deprecated identifier without a suffix,
/// which publishers write for either.
/// </remarks>
internal static class LicenseRepetition
{
    /// <summary>The PyPI license classifiers. A lone <c>*</c> marks one that names no license and so contradicts none.</summary>
    private static readonly (byte[] Value, byte[] Identifiers)[] Classifiers =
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
        ("License :: OSI Approved :: Attribution Assurance License"u8.ToArray(), "AAL"u8.ToArray()),
        ("License :: OSI Approved :: Common Public License"u8.ToArray(), "CPL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: Eiffel Forum License"u8.ToArray(), "EFL-*"u8.ToArray()),
        ("License :: OSI Approved :: IBM Public License"u8.ToArray(), "IPL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: Intel Open Source License"u8.ToArray(), "Intel"u8.ToArray()),
        ("License :: OSI Approved :: MirOS License (MirOS)"u8.ToArray(), "MirOS"u8.ToArray()),
        ("License :: OSI Approved :: Motosoto License"u8.ToArray(), "Motosoto"u8.ToArray()),
        ("License :: OSI Approved :: NASA Open Source Agreement v1.3 (NASA-1.3)"u8.ToArray(), "NASA-1.3"u8.ToArray()),
        ("License :: OSI Approved :: Nethack General Public License"u8.ToArray(), "NGPL"u8.ToArray()),
        ("License :: OSI Approved :: Nokia Open Source License"u8.ToArray(), "Nokia"u8.ToArray()),
        ("License :: OSI Approved :: Open Group Test Suite License"u8.ToArray(), "OGTSL"u8.ToArray()),
        ("License :: OSI Approved :: Python License (CNRI Python License)"u8.ToArray(), "CNRI-Python*"u8.ToArray()),
        ("License :: OSI Approved :: Qt Public License (QPL)"u8.ToArray(), "QPL-1.0*"u8.ToArray()),
        ("License :: OSI Approved :: Ricoh Source Code Public License"u8.ToArray(), "RSCPL"u8.ToArray()),
        ("License :: OSI Approved :: Sleepycat License"u8.ToArray(), "Sleepycat"u8.ToArray()),
        ("License :: OSI Approved :: Sun Industry Standards Source License (SISSL)"u8.ToArray(), "SISSL*"u8.ToArray()),
        ("License :: OSI Approved :: Sun Public License"u8.ToArray(), "SPL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: Vovida Software License 1.0"u8.ToArray(), "VSL-1.0"u8.ToArray()),
        ("License :: OSI Approved :: X.Net License"u8.ToArray(), "Xnet"u8.ToArray()),
        ("License :: Aladdin Free Public License (AFPL)"u8.ToArray(), "Aladdin"u8.ToArray()),
        ("License :: CeCILL-B Free Software License Agreement (CECILL-B)"u8.ToArray(), "CECILL-B"u8.ToArray()),
        ("License :: CeCILL-C Free Software License Agreement (CECILL-C)"u8.ToArray(), "CECILL-C"u8.ToArray()),
        ("License :: Eiffel Forum License (EFL)"u8.ToArray(), "EFL-*"u8.ToArray()),
        ("License :: Netscape Public License (NPL)"u8.ToArray(), "NPL-*"u8.ToArray()),
        ("License :: Nokia Open Source License (NOKOS)"u8.ToArray(), "Nokia"u8.ToArray()),
    ];

    /// <summary>Spellings that license fields use, compared without regard to ASCII case. Ol resolves none of them.</summary>
    private static readonly (byte[] Value, byte[] Identifiers)[] Spellings =
    [
        ("Apache"u8.ToArray(), "Apache-*"u8.ToArray()),
        ("Apache License"u8.ToArray(), "Apache-*"u8.ToArray()),
        ("Apache Software License"u8.ToArray(), "Apache-*"u8.ToArray()),
        ("Apache 2"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache-2"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache 2.0"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache v2"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache v2.0"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache 2.0 License"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache-2.0 License"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache License 2"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache License v2.0"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache License Version 2.0"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache License, Version 2.0"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache Software License, Version 2.0, http://www.apache.org/licenses/LICENSE-2.0"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("Apache Software License 2.0"u8.ToArray(), "Apache-2.0"u8.ToArray()),
        ("BSD"u8.ToArray(), "BSD-* 0BSD"u8.ToArray()),
        ("BSD License"u8.ToArray(), "BSD-* 0BSD"u8.ToArray()),
        ("BSD 2-Clause"u8.ToArray(), "BSD-2-Clause*"u8.ToArray()),
        ("BSD 2-Clause License"u8.ToArray(), "BSD-2-Clause*"u8.ToArray()),
        ("2-Clause BSD"u8.ToArray(), "BSD-2-Clause*"u8.ToArray()),
        ("Simplified BSD"u8.ToArray(), "BSD-2-Clause*"u8.ToArray()),
        ("Simplified BSD License"u8.ToArray(), "BSD-2-Clause*"u8.ToArray()),
        ("FreeBSD"u8.ToArray(), "BSD-2-Clause*"u8.ToArray()),
        ("BSD 3-Clause"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("BSD 3-Clause License"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("3-Clause BSD"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("3-Clause BSD License"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("New BSD"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("New BSD License"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("Modified BSD"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("Modified BSD License"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("Revised BSD License"u8.ToArray(), "BSD-3-Clause*"u8.ToArray()),
        ("MIT Licence"u8.ToArray(), "MIT"u8.ToArray()),
        ("MIT License (MIT)"u8.ToArray(), "MIT"u8.ToArray()),
        ("Expat"u8.ToArray(), "MIT"u8.ToArray()),
        ("Expat License"u8.ToArray(), "MIT"u8.ToArray()),
        ("ISCL"u8.ToArray(), "ISC"u8.ToArray()),
        ("MPL 2.0"u8.ToArray(), "MPL-2.0 MPL-2.0-no-copyleft-exception"u8.ToArray()),
        ("MPLv2"u8.ToArray(), "MPL-2.0 MPL-2.0-no-copyleft-exception"u8.ToArray()),
        ("MPLv2.0"u8.ToArray(), "MPL-2.0 MPL-2.0-no-copyleft-exception"u8.ToArray()),
        ("PSF"u8.ToArray(), "PSF-2.0 Python-2.0 Python-2.0.1"u8.ToArray()),
        ("PSFL"u8.ToArray(), "PSF-2.0 Python-2.0 Python-2.0.1"u8.ToArray()),
        ("PSF License"u8.ToArray(), "PSF-2.0 Python-2.0 Python-2.0.1"u8.ToArray()),
        ("Python Software Foundation License"u8.ToArray(), "PSF-2.0 Python-2.0 Python-2.0.1"u8.ToArray()),
        ("Public Domain"u8.ToArray(), "CC0-1.0 Unlicense"u8.ToArray()),
        ("GPL"u8.ToArray(), "GPL-*"u8.ToArray()),
        ("GPLv2"u8.ToArray(), "GPL-2.0*"u8.ToArray()),
        ("GPLv2+"u8.ToArray(), "GPL-2.0-or-later GPL-2.0+ GPL-2.0"u8.ToArray()),
        ("GPLv3"u8.ToArray(), "GPL-3.0*"u8.ToArray()),
        ("GPLv3+"u8.ToArray(), "GPL-3.0-or-later GPL-3.0+ GPL-3.0"u8.ToArray()),
        ("LGPL"u8.ToArray(), "LGPL-*"u8.ToArray()),
        ("GNU LGPL"u8.ToArray(), "LGPL-*"u8.ToArray()),
        ("LGPLv2"u8.ToArray(), "LGPL-2.0* LGPL-2.1*"u8.ToArray()),
        ("LGPLv2+"u8.ToArray(), "LGPL-2.0-or-later LGPL-2.0+ LGPL-2.0 LGPL-2.1-or-later LGPL-2.1+ LGPL-2.1"u8.ToArray()),
        ("LGPLv3"u8.ToArray(), "LGPL-3.0*"u8.ToArray()),
        ("LGPLv3+"u8.ToArray(), "LGPL-3.0-or-later LGPL-3.0+ LGPL-3.0"u8.ToArray()),
        ("AGPLv3"u8.ToArray(), "AGPL-3.0*"u8.ToArray()),
        ("AGPLv3+"u8.ToArray(), "AGPL-3.0-or-later AGPL-3.0"u8.ToArray()),
        ("ZPL 2.1"u8.ToArray(), "ZPL-2.1"u8.ToArray()),
        ("zlib/libpng"u8.ToArray(), "Zlib libpng*"u8.ToArray()),
    ];

    /// <summary>Reports whether Ol knows which licenses <paramref name="value"/> can stand for.</summary>
    public static bool IsKnown(ReadOnlySpan<byte> value) => !Find(value).IsEmpty;

    /// <summary>Reports whether <paramref name="value"/> states nothing beyond a license that <paramref name="expression"/> names.</summary>
    /// <param name="value">The value as the source wrote it.</param>
    /// <param name="expression">The normalized SPDX expression.</param>
    public static bool IsNamedBy(ReadOnlySpan<byte> value, ReadOnlySpan<byte> expression)
    {
        var identifiers = Find(value);
        return !identifiers.IsEmpty && SpdxExpressionRelation.NamesAny(expression, identifiers);
    }

    /// <summary>Reports whether the claim of <paramref name="other"/> names the license that <paramref name="value"/> stands for.</summary>
    /// <remarks>
    /// Ol writes a set of licenses with <c>;</c>, so its members are compared one by one. Free text with the same spelling
    /// is not a set. A license field such as <c>GPL</c> is not set aside beside a shared text, which leaves the license open.
    /// </remarks>
    public static bool IsNamedBy(ReadOnlySpan<byte> value, in LicenseCandidate other)
    {
        var claim = other.Normalized.Span;
        // Another value Ol cannot read names nothing, even when it starts like an identifier.
        if (other.Kind is not (LicenseCandidateKind.LicenseSet or LicenseCandidateKind.SharedText)) return IsNamedBy(value, claim) && Find(other.Raw.Span).IsEmpty;
        if (other.Kind == LicenseCandidateKind.SharedText && !PyPiLicenseClassifier.IsClassifier(value)) return false;
        foreach (var range in claim.Split("; "u8))
        {
            if (IsNamedBy(value, claim[range])) return true;
        }

        return false;
    }

    /// <summary>Reports whether <paramref name="value"/> names a license and <paramref name="expression"/> is not that license alone.</summary>
    /// <remarks>
    /// The expression can leave the license out, offer another one beside it, or require more. A value Ol does not know,
    /// and a classifier that names no license, name nothing to compare.
    /// </remarks>
    public static bool NamesOtherThan(ReadOnlySpan<byte> value, ReadOnlySpan<byte> expression)
    {
        var identifiers = Find(value);
        if (identifiers.IsEmpty || identifiers.SequenceEqual("*"u8)) return false;
        var remainder = expression;
        // An expression that is one license names no other, so the first identifier decides.
        return !SpdxExpressionRelation.TryTakeNamed(ref remainder, identifiers, out var identifier) || !SpdxExpressionRelation.IsSubsetOf(expression, identifier);
    }

    /// <summary>Takes the next license identifier in an expression that <paramref name="value"/> can stand for.</summary>
    public static bool TryTakeNamed(ReadOnlySpan<byte> value, ref ReadOnlySpan<byte> remainder, out ReadOnlySpan<byte> identifier)
        => SpdxExpressionRelation.TryTakeNamed(ref remainder, Find(value), out identifier);

    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> value)
    {
        foreach (var (known, identifiers) in Classifiers)
        {
            if (value.SequenceEqual(known)) return identifiers;
        }

        foreach (var (known, identifiers) in Spellings)
        {
            if (Ascii.EqualsIgnoreCase(value, known)) return identifiers;
        }

        return default;
    }
}
