using BenchmarkDotNet.Attributes;
using Ol.Core.Generated;
using Ol.Core.Spdx;
using System.Text;

[MemoryDiagnoser]
public class SpdxLicenseTextMatcherBenchmark
{
    private const string MitTemplate = """
        <<beginOptional>>MIT License

        <<endOptional>>Copyright (c) <<var;name="copyright";original="<year> <copyright holders>";match=".{0,5000}">>

        Permission is hereby granted, free of charge, to any person obtaining a copy
        of this software and associated documentation files (the "Software"), to deal
        in the Software without restriction, including without limitation the rights
        to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
        copies of the Software, and to permit persons to whom the Software is
        furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all
        copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
        IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
        FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
        AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
        LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
        OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
        SOFTWARE.
        """;

    private const string MitText = """
        MIT License

        Copyright (c) .NET Foundation and Contributors

        Permission is hereby granted, free of charge, to any person obtaining a copy
        of this software and associated documentation files (the "Software"), to deal
        in the Software without restriction, including without limitation the rights
        to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
        copies of the Software, and to permit persons to whom the Software is
        furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all
        copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
        IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
        FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
        AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
        LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
        OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
        SOFTWARE.
        """;

    // Shares its opening terms with the many other BSD templates, so most of its candidates fail late.
    private const string BsdText = """
        Copyright (c) 2019 Example. All rights reserved.

        Redistribution and use in source and binary forms, with or without
        modification, are permitted provided that the following conditions are
        met:

           * Redistributions of source code must retain the above copyright
        notice, this list of conditions and the following disclaimer.
           * Redistributions in binary form must reproduce the above
        copyright notice, this list of conditions and the following disclaimer
        in the documentation and/or other materials provided with the
        distribution.
           * Neither the name of Example nor the names of its
        contributors may be used to endorse or promote products derived from
        this software without specific prior written permission.

        THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
        "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
        LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
        A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
        OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
        SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
        LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
        DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
        THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
        (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
        OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
        """;

    // Reproduces no license, so no template matches and the URL decides.
    private const string ApacheNotice = """
        Copyright 2020 Example

        Licensed under the Apache License, Version 2.0 (the "License");
        you may not use this file except in compliance with the License.
        You may obtain a copy of the License at

            http://www.apache.org/licenses/LICENSE-2.0

        Unless required by applicable law or agreed to in writing, software
        distributed under the License is distributed on an "AS IS" BASIS,
        WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
        See the License for the specific language governing permissions and
        limitations under the License.
        """;

    private readonly SpdxLicenseTextMatcher matcher = new(
        "benchmark",
        [new SpdxLicenseTextTemplate("MIT", MitTemplate)]);
    private readonly byte[] licenseText = Encoding.UTF8.GetBytes(MitText);
    private readonly byte[] bsdText = Encoding.UTF8.GetBytes(BsdText);
    private readonly byte[] apacheNotice = Encoding.UTF8.GetBytes(ApacheNotice);
    private readonly byte[] bundledCorpus;
    private readonly SpdxLicenseIndex bundledIndex;
    private readonly SpdxLicenseTextMatcher bundledMatcher;

    public SpdxLicenseTextMatcherBenchmark()
    {
        using var stream = typeof(SpdxLicenseTextCorpus).Assembly.GetManifestResourceStream(SpdxLicenseTextCorpus.EmbeddedResourceName)!;
        using var output = new MemoryStream();
        stream.CopyTo(output);
        bundledCorpus = output.ToArray();
        var spdx = SpdxData.Load(null);
        bundledIndex = spdx.Index;
        bundledMatcher = spdx.Matcher;
    }

    [Benchmark]
    public bool Match() => matcher.TryMatch(licenseText, out _);

    [Benchmark]
    public bool MatchBundledCorpus() => bundledMatcher.TryMatch(licenseText, out _);

    [Benchmark]
    public bool MatchBundledCorpusBsd() => bundledMatcher.TryMatch(bsdText, out _);

    [Benchmark]
    public bool MatchBundledCorpusDeclaredUrl() => bundledMatcher.TryMatch(apacheNotice, out _);

    /// <summary>Identifies as the collectors do, which also measures what remains unexplained.</summary>
    [Benchmark]
    public bool ExplainBundledCorpusBsd() => bundledMatcher.TryIdentify(bsdText, out _, out _, out _);

    [Benchmark]
    public string ValidateBundledCorpus()
        => SpdxLicenseTextCorpus.Validate(bundledCorpus);

    [Benchmark]
    public SpdxLicenseIndex ConstructBundledIndex()
        => new(
            SpdxGeneratedLicenseData.LicenseIds,
            SpdxGeneratedLicenseData.ExceptionIds,
            SpdxGeneratedLicenseData.DeprecatedLicenseIds,
            SpdxGeneratedLicenseData.LicenseNames,
            SpdxGeneratedLicenseData.SeeAlsoUrls,
            SpdxGeneratedLicenseData.SeeAlsoLicenseIds,
            SpdxGeneratedLicenseData.LicenseIdsUtf8);

    [Benchmark]
    public SpdxLicenseTextMatcher ConstructBundledCorpus()
    {
        using var stream = new MemoryStream(bundledCorpus, writable: false);
        return SpdxLicenseTextCorpus.LoadMatcher(stream, bundledIndex);
    }
}
