using System.Collections.Immutable;
using TwdJp.Formats.Meta;

namespace TwdJp.Formats.Landb;

/// <summary>
/// 言語データベース（.landb）1 ファイル分。
/// </summary>
/// <remarks>
/// 既定セクションの構造（Definitive Series, 実データで確認済み）:
/// <code>
/// Prefix   : 先頭の 2 ブロック（UID::Owner / UID::Generator 相当。中身は保持するだけ。
///            サイズは 8 に限る（マップの位置のずれを検出するため。LandbCodec の PrefixPayloadSize の注））
/// Map      : blockSize(i32) count(i32) [LandbEntry] × count   … mLanguageResources
/// Suffix   : 残り（LocalizationRegistry, mFlags, mProjectID, mExpandedIDRanges。保持するだけ）
/// </code>
/// デバッグセクションには各エントリのシンボル名（"396378113.lang" 等）が並ぶが、
/// 本文の差し替えではシンボルは変えないため、不透明なまま保持する。
/// </remarks>
/// <param name="Container">元のメタストリーム。シリアライズ時は既定セクションだけを作り直して差し替える。</param>
/// <param name="Prefix">マップより前のバイト列（ブロックのサイズ欄を含む生データ）。</param>
/// <param name="Entries">言語リソースのエントリ（ファイル内の順序どおり）。</param>
/// <param name="Suffix">マップより後ろのバイト列。</param>
public sealed record LandbFile(
    MetaStream Container,
    ImmutableArray<byte> Prefix,
    ImmutableArray<LandbEntry> Entries,
    ImmutableArray<byte> Suffix);

/// <summary>
/// 言語リソース 1 件（Map&lt;int, LanguageRes&gt; の 1 要素）。
/// </summary>
/// <remarks>
/// バイナリ上の並び:
/// <code>
/// Key              i32   マップのキー（通常 Id と同値）
/// ResNameCrc       u64   シンボル（"&lt;Id&gt;.lang" の CRC64）
/// Id               i32
/// IdAlias          i32
/// AnimationHandle  ブロック（Handle&lt;AnimOrChore&gt;）
/// VoiceHandle      ブロック（Handle&lt;SoundData&gt;）
/// SharedArray      ブロック（DCArray。実データでは常に空）
/// LengthOverride   4 バイト（float）
/// ResolvedLocal    ブロック {
///     Speaker      ブロック { len(i32) 文字列 }   話者名
///     Text         ブロック { len(i32) 文字列 }   本文（^font:…^ や {AngryA} 等のタグを含む）
///     LocalTail    残り（LocalizeInfo ブロック等。保持するだけ）
/// }
/// LocalizeInfo     ブロック
/// Flags            u32
/// </code>
/// 文字列は原則 UTF-8 だが、一部は Windows-1252 で格納されている（<see cref="LandbString"/> 参照）。
/// 翻訳で書き換えるのは <see cref="Speaker"/> と <see cref="Text"/> のみ。
/// ブロックサイズはシリアライズ時にすべて再計算する。
/// </remarks>
public sealed record LandbEntry(
    int Key,
    ulong ResNameCrc,
    int Id,
    int IdAlias,
    ImmutableArray<byte> AnimationHandle,
    ImmutableArray<byte> VoiceHandle,
    ImmutableArray<byte> SharedArray,
    ImmutableArray<byte> LengthOverride,
    LandbString Speaker,
    LandbString Text,
    ImmutableArray<byte> LocalTail,
    ImmutableArray<byte> LocalizeInfo,
    uint Flags);
