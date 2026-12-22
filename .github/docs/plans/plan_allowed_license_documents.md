# ライセンス文書の許可 計画

SPDX ID で判定できないライセンスを、条文単位で許可する。実装済みで、残る作業は「移行」だけである。背景の計測には ol 0.9.6 を使った (2026-12-22)。

## 背景

Cysharp/Actions の共有 baseline 111 件のうち 101 件は、同じ Microsoft .NET Library License である。同梱された条文は 2 種類で、空白以外の違いはない。それでも baseline はバージョンごとに登録が要るため、依存のバージョンが違うリポジトリで CI が落ちる。

## 仕様

### 許可の指定

許可する条文は、SHA-256 で指定する。ハッシュは `scan` が計算し、`check` が未許可の条文とともに表示する。

```text
ol check --report scan.json --allow-licenses MIT \
  --allow-license-documents <sha256>,<sha256> \
  --baseline ol-baseline.json --update-baseline
```

`--update-baseline` を付けると、許可を baseline に保存する。以後は `--baseline` だけでよい。付けなければ、その実行だけの許可になる。

### baseline の形式

```json
{
  "schemaVersion": 1,
  "acknowledged": [],
  "allowedLicenseDocuments": [
    {
      "title": "Microsoft .NET Library License",
      "reason": "再頒布条件を確認済み",
      "contentSha256": "f1db688d8481c91a452fabcea5060a23da9ea5088329b58c478a040e2e426297",
      "declaredLicenseReferences": ["http://go.microsoft.com/fwlink/?LinkId=329770"],
      "claims": [],
      "example": "pkg:nuget/Microsoft.CSharp@4.0.1",
      "path": "dotnet_library_license.txt"
    }
  ]
}
```

| Field | 記入 | 用途 |
|---|---|---|
| `title`, `reason` | 人 (任意) | 何のライセンスを、なぜ許可したか |
| `contentSha256`, `declaredLicenseReferences`, `claims` | ol | 照合。`claims` は、ほかの証跡にあるライセンスの主張 |
| `example`, `path` | ol | 許可した条文の実物を開くための情報 |

同じ条文でも、参照か主張が違えば別のエントリにする。

`--update-baseline` は既存のエントリと、人が書いた内容を残す。許可した部品は `acknowledged` に書かない。条文を自動で許可することはない。保存済みでなく、許可できる部品にもないハッシュを保存しようとした場合と、置き換える baseline が壊れている場合は、exit `1` とする。

### 許可の条件

次をすべて満たす部品を許可する。

1. baseline で承認できる部品である。収集エラーがなく、列挙されたライセンスにも許可していないものがない。
2. SPDX と一致しない文書が 1 つ以上あり、すべて許可済みである。読めなかった文書はハッシュがないので、許可できない。
3. 参照と主張が、エントリと同じである。保存しない許可では確認しない。

| 変化 | 結果 |
|---|---|
| バージョンだけ | 許可が続く |
| 条文、参照、主張のどれか | 違反 |
| 許可していない SPDX ID が見つかった | 違反 |

許可しても status は変えない。

### 条文の収集

同梱ファイルを読める NuGet、npm、Cargo、pip、Go を対象とする。

| 優先 | ファイル | SPDX 判定 |
|---|---|---|
| 1 | パッケージが指定したファイル | する |
| 2 | `LICENSE`、`COPYING` などの標準名 | する |
| 3 | 直下にある、名前に `license` か `licence` を含むファイル | しない |

3 を新たに加え、1 と 2 がないときだけ使う。同梱した第三者のライセンスかもしれないので、判定には使わず、ハッシュだけを記録する。

3 で読むのは、拡張子がないファイル、文書の拡張子を持つファイル、`2.0` のようなバージョンで終わるファイルに限る。`license.go` や `License.dll` を除くためである。SPDX ID が判明した部品と、すでに文書がある部品では、3 を使わない。

3 で見つかっても、宣言された GitHub ファイルの取得は続ける。以前の「文書が 1 つでもあれば取得しない」という条件のままでは、判定できていた部品が `unknown` になりうるためである。

### 表示

許可した条文と未許可の条文を、それぞれ表にする。

| License | Packages | Declared reference | Claims | Document |
|---|---:|---|---|---|
| Microsoft .NET Library License | 74 | `http://go.microsoft.com/fwlink/?LinkId=329770` | - | dotnet_library_license.txt (`f1db688d...`) |

`title` がなければ `(untitled)` とする。markdown では、対象パッケージを折りたたんで表示する。未許可の表では、コピーして指定できるようハッシュを省略しない。

## 採らない案

| 案 | 理由 |
|---|---|
| バージョンなしのパッケージ許可 | ライセンスが変わっても通る |
| 参照 URL の内容をハッシュにする | URL の内容は変わりうる。`LinkId=329770` の転送先は条文ではなく概要ページである |
| 空白を正規化したハッシュ | 減るのは 1 エントリだけで、正規化規則が互換性契約になる |
| `dotnet_library_license` だけを収集名に加える | ベンダーごとに ol の変更が要る |
| 専用の許可ファイル | baseline で共有と合成ができる |

## 移行

収集が増えると fingerprint が変わり、共有 baseline の 101 件が失効する。残る 10 件は変わらない。ol 0.9.6 は baseline の未知の項目を無視するので、次の順なら CI は落ちない。

1. 共有 baseline に、Microsoft の条文 2 件の許可を加える。
2. 新しい ol を公開する。
3. 不要になった 101 件を消す。SBOM だけを scan する利用者がいれば残す。

古い ol で `--update-baseline` を実行すると、許可は消える。

## 確認結果

- UniTask の `unknown` 94 件のうち、85 件が 2 エントリで許可され、残る 9 件は `acknowledged` になった。
- 移行の 1 の状態で、ol 0.9.6 も新しい ol も check に成功した。3 の状態でも、新しい ol は成功した。

## 実装して分かったこと

- 1 つの部品が複数の参照を持てるので、参照は配列にした。
- 同じパッケージは assets file ごとに収集される。3 の文書を毎回記録すると、プロジェクト数で fingerprint が変わる。そのため最初の assets file でだけ記録する。1 と 2 の文書には、以前からこの重複がある。
- 空のファイルを先に作って `--update-baseline` する使い方がある。空の baseline は、エラーにせず置き換える。
- 読めないファイルを無視すると、隣の文書を許可しただけで部品が通る。そのため、読めなかったことも証跡に残す。取得に失敗した GitHub ファイルと、pip が宣言したのに存在しないファイルも同じである。
- 人が baseline を編集すると、BOM が付くことがある。BOM 付きの baseline も読む。

## 対象外

- 同梱ファイルを読めない Maven、pnpm、Yarn、Composer、Bundler、SwiftPM、CocoaPods。
- Go の `PATENTS` など、名前に `license` を含まない文書。
- baseline の fingerprint に `contentSha256` を含めること。
- 定期 scan と更新 PR の自動作成。Cysharp/Actions で扱う。
