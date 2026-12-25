using System.Collections.Frozen;

namespace JustGitNet.Code;

/// <summary>How a language is read. Most differ only in their words and quotes; the others have a shape of their own.</summary>
public enum Grammar
{
    Code,
    Markup,
    Style,
    Yaml,
    Settings,
    Markdown,
    Makefile,
}

/// <summary>
/// One way to write a text in a language. Hole is where code begins and ends inside it, such as "${" and "}". IsRaw: ends with
/// as many quotes as it began with. IsShort: a single character, so that a lone quote is not taken for a beginning.
/// </summary>
public sealed record Quote(
    string Open, string Close, char Escape = '\\', bool Lines = false, bool Doubled = false, (string Open, char Close)? Hole = null,
    bool IsRaw = false, bool IsShort = false);

/// <summary>What the colours need to know about a programming language.</summary>
public sealed class Language
{
    public required string Name { get; init; }

    public Grammar Grammar { get; init; }

    /// <summary>Not data, settings or prose.</summary>
    public bool IsCode => Grammar is not (Grammar.Yaml or Grammar.Settings or Grammar.Markdown) && Name is not ("JSON" or "XML");

    public FrozenSet<string> Keywords { get; init; } = [];

    /// <summary>Words that are values: true, null.</summary>
    public FrozenSet<string> Constants { get; init; } = [];

    public string[] LineComments { get; init; } = [];

    public (string Open, string Close)[] BlockComments { get; init; } = [];

    public bool HasNestedComments { get; init; }

    /// <summary>Tried in this order, so longer openings come first.</summary>
    public Quote[] Quotes { get; init; } = [];

    /// <summary>A comment or a quote begins only after a space: "a#b" and "don't" are ordinary words.</summary>
    public bool NeedsSpace { get; init; }

    /// <summary>Keywords mean something only as the first word of a line.</summary>
    public bool HasKeywordsFirst { get; init; }

    /// <summary>Characters besides letters, digits and "_" that belong to a word.</summary>
    public string WordMarks { get; init; } = "";

    /// <summary>Characters that may stand between digits.</summary>
    public string DigitMarks { get; init; } = "_";

    /// <summary>Words with a capital letter are types.</summary>
    public bool HasTypes { get; init; }

    public bool HasFunctions { get; init; } = true;

    public bool HasNumbers { get; init; } = true;

    /// <summary>"$name" is a variable.</summary>
    public bool HasVariables { get; init; }

    /// <summary>The colour of "@name", if that means something.</summary>
    public char AtWords { get; init; }

    /// <summary>Lines such as "#include".</summary>
    public bool HasDirectives { get; init; }

    public bool HasRegex { get; init; }

    /// <summary>Tags may stand in the code.</summary>
    public bool HasTags { get; init; }

    /// <summary>Texts that go on after "&lt;&lt;END" until a line "END".</summary>
    public bool HasHereDocs { get; init; }

    /// <summary>A text before ":" is a name.</summary>
    public bool HasKeyQuotes { get; init; }

    private static readonly Quote Double = new("\"", "\"");
    private static readonly Quote Single = new("'", "'");
    private static readonly Quote Letter = new("'", "'", IsShort: true);
    private static readonly Quote ThreeDouble = new("\"\"\"", "\"\"\"", Lines: true);
    private static readonly Quote ThreeSingle = new("'''", "'''", Lines: true);
    private static readonly Quote DoubledSingle = new("'", "'", '\0', Lines: true, Doubled: true);
    private static readonly Quote Template = new("`", "`", Lines: true, Hole: ("${", '}'));
    private static readonly Quote Filled = new("\"", "\"", Hole: ("${", '}'));

    private static readonly Quote[] CSharpQuotes =
    [
        new("$\"\"\"", "\"\"\"", '\0', Lines: true, IsRaw: true), new("\"\"\"", "\"\"\"", '\0', Lines: true, IsRaw: true),
        new("$@\"", "\"", '\0', Lines: true, Doubled: true, Hole: ("{", '}')), new("@$\"", "\"", '\0', Lines: true, Doubled: true, Hole: ("{", '}')),
        new("@\"", "\"", '\0', Lines: true, Doubled: true), new("$\"", "\"", Hole: ("{", '}')), Double, Single,
    ];

    private static readonly (string, string)[] Stars = [("/*", "*/")];

    private static FrozenSet<string> Words(string words, bool ignoreCase = false) =>
        words.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    // ---- The languages ----

    private static readonly Language CSharp = new()
    {
        Name = "C#", LineComments = ["//"], BlockComments = Stars, HasTypes = true, HasDirectives = true, Quotes = CSharpQuotes,
        Keywords = Words("abstract add and as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern file finally fixed float for foreach from get global goto group if implicit in init int interface internal into is join let lock long nameof namespace new nint not nuint object on operator or orderby out override params partial private protected public readonly record ref remove required return sbyte scoped sealed select set short sizeof stackalloc static string struct switch this throw try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield"),
        Constants = Words("true false null"),
    };

    private static readonly Language JavaScript = new()
    {
        Name = "JavaScript", LineComments = ["//"], BlockComments = Stars, HasTypes = true, HasRegex = true, HasTags = true, AtWords = 'f', WordMarks = "$",
        Quotes = [Template, Double, Single],
        Keywords = Words("async await break case catch class const continue debugger default delete do else export extends finally for from function get if import in instanceof let new of return set static super switch this throw try typeof var void while with yield"),
        Constants = Words("true false null undefined NaN Infinity"),
    };

    private static readonly Language TypeScript = new()
    {
        Name = "TypeScript", LineComments = ["//"], BlockComments = Stars, HasTypes = true, HasRegex = true, HasTags = true, AtWords = 'f', WordMarks = "$",
        Quotes = [Template, Double, Single],
        Keywords = Words("abstract any as asserts async await bigint boolean break case catch class const constructor continue debugger declare default delete do else enum export extends finally for from function get if implements import in infer instanceof interface is keyof let namespace never new number object of override private protected public readonly return satisfies set static string super switch symbol this throw try type typeof unknown var void while with yield"),
        Constants = Words("true false null undefined NaN Infinity"),
    };

    private static readonly Language Css = new()
    {
        Name = "CSS", Grammar = Grammar.Style, BlockComments = Stars, Quotes = [Double, Single],
    };

    private static readonly Language Json = new()
    {
        Name = "JSON", LineComments = ["//"], BlockComments = Stars, HasFunctions = false, HasKeyQuotes = true, Quotes = [Double],
        Constants = Words("true false null"),
    };

    private static readonly Language Xml = new() { Name = "XML", Grammar = Grammar.Markup };

    private static readonly Language Html = new() { Name = "HTML", Grammar = Grammar.Markup, HasTags = true };

    private static readonly Language Shell = new()
    {
        Name = "Shell", LineComments = ["#"], NeedsSpace = false, HasVariables = true, HasHereDocs = true, WordMarks = "-",
        Quotes = [new("\"", "\"", Lines: true, Hole: ("$(", ')')), new("'", "'", '\0', Lines: true)],
        Keywords = Words("case do done elif else esac export fi for function if in local readonly return select set shift source then trap unset until while"),
        Constants = Words("true false"),
    };

    private static readonly Language Python = new()
    {
        Name = "Python", LineComments = ["#"], HasTypes = true, AtWords = 'f', Quotes = [ThreeDouble, ThreeSingle, Double, Single],
        Keywords = Words("and as assert async await break case class continue def del elif else except finally for from global if import in is lambda match nonlocal not or pass raise return self try while with yield"),
        Constants = Words("True False None"),
    };

    private static readonly Language Yaml = new()
    {
        Name = "YAML", Grammar = Grammar.Yaml, LineComments = ["#"], NeedsSpace = true, WordMarks = "-./", HasFunctions = false, HasKeyQuotes = true,
        Quotes = [Double, new("'", "'", '\0', Doubled: true)], Constants = Words("true false null yes no on off", ignoreCase: true),
    };

    private static readonly Language Markdown = new()
    {
        Name = "Markdown", Grammar = Grammar.Markdown, BlockComments = [("<!--", "-->")], HasFunctions = false, HasNumbers = false,
        Quotes = [new("`", "`", '\0')],
    };

    private static Language C(string name, string more, bool hasTypes = true, char at = '\0') => new()
    {
        Name = name, LineComments = ["//"], BlockComments = Stars, HasDirectives = true, HasTypes = hasTypes, DigitMarks = "_'", AtWords = at,
        Quotes = [new("R\"(", ")\"", '\0', Lines: true), Double, Single],
        Keywords = Words("auto break case char const continue default do double else enum extern float for goto if inline int long register return short signed sizeof static struct switch typedef union unsigned void volatile while bool " + more),
        Constants = Words("true false NULL nullptr nil YES NO"),
    };

    private static Language Settings(string name, string[] comments, params Quote[] quotes) => new()
    {
        Name = name, Grammar = Grammar.Settings, LineComments = comments, NeedsSpace = true, WordMarks = "-./", HasFunctions = false, Quotes = quotes,
        Constants = Words("true false yes no on off", ignoreCase: true),
    };

    /// <summary>Each with the endings and whole names of its files, and with other names it has in code blocks.</summary>
    private static readonly (Language Language, string Endings, string FileNames, string Aliases)[] Table =
    [
        (CSharp, "cs csx", "", "csharp"),
        (new()
        {
            Name = "Java", LineComments = ["//"], BlockComments = Stars, HasTypes = true, AtWords = 'f', Quotes = [ThreeDouble, Double, Single],
            Keywords = Words("abstract assert boolean break byte case catch char class const continue default do double else enum exports extends final finally float for if implements import instanceof int interface long module native new non-sealed package permits private protected public record requires return sealed short static strictfp super switch synchronized this throw throws transient try var void volatile when while yield"),
            Constants = Words("true false null"),
        }, "java", "", ""),
        (new()
        {
            Name = "Kotlin", LineComments = ["//"], BlockComments = Stars, HasNestedComments = true, HasTypes = true, AtWords = 'f',
            Quotes = [ThreeDouble, Filled, Letter],
            Keywords = Words("abstract actual annotation as break by catch class companion const constructor continue crossinline data do else enum expect external final finally for fun get if import in infix init inline inner interface internal is lateinit noinline object open operator out override package private protected public reified return sealed set super suspend tailrec this throw try typealias val value var vararg when where while"),
            Constants = Words("true false null"),
        }, "kt kts", "", ""),
        (new()
        {
            Name = "Scala", LineComments = ["//"], BlockComments = Stars, HasNestedComments = true, HasTypes = true, AtWords = 'f',
            Quotes = [ThreeDouble, Filled, Letter],
            Keywords = Words("abstract case catch class def do else enum export extends extension final finally for given if implicit import lazy match new object override package private protected return sealed super then this throw trait try type using val var while with yield"),
            Constants = Words("true false null"),
        }, "scala sc sbt", "", ""),
        (new()
        {
            Name = "Groovy", LineComments = ["//"], BlockComments = Stars, HasTypes = true, AtWords = 'f', Quotes = [ThreeDouble, ThreeSingle, Filled, Single],
            Keywords = Words("abstract as assert boolean break byte case catch char class const continue def default do double else enum extends final finally float for if implements import in instanceof int interface long new package private protected public return short static super switch this throw throws trait try var void while"),
            Constants = Words("true false null"),
        }, "groovy gradle", "Jenkinsfile", ""),
        (JavaScript, "js mjs cjs jsx", "", "node"),
        (TypeScript, "ts mts cts tsx", "", ""),
        (Python, "py pyw pyi", "", "python3"),
        (new()
        {
            Name = "Go", LineComments = ["//"], BlockComments = Stars, HasTypes = true, Quotes = [new("`", "`", '\0', Lines: true), Double, Single],
            Keywords = Words("any bool break byte case chan complex128 complex64 const continue default defer else error fallthrough float32 float64 for func go goto if import int int16 int32 int64 int8 interface map package range return rune select string struct switch type uint uint16 uint32 uint64 uint8 uintptr var"),
            Constants = Words("true false nil iota"),
        }, "go", "", "golang"),
        (new()
        {
            Name = "Rust", LineComments = ["//"], BlockComments = Stars, HasNestedComments = true, HasTypes = true,
            Quotes = [new("r##\"", "\"##", '\0', Lines: true), new("r#\"", "\"#", '\0', Lines: true), new("r\"", "\"", '\0', Lines: true), new("\"", "\"", Lines: true), Letter],
            Keywords = Words("as async await bool break char const continue crate dyn else enum extern f32 f64 fn for i128 i16 i32 i64 i8 if impl in isize let loop match mod move mut pub ref return self Self static str struct super trait type u128 u16 u32 u64 u8 union unsafe use usize where while"),
            Constants = Words("true false"),
        }, "rs", "", ""),
        (C("C", "restrict", hasTypes: false), "c h", "", ""),
        (C("C++", "alignas alignof catch char16_t char32_t char8_t class co_await co_return co_yield concept consteval constexpr constinit const_cast decltype delete dynamic_cast explicit export final friend import module mutable namespace new noexcept operator override private protected public reinterpret_cast requires static_assert static_cast template this thread_local throw try typeid typename using virtual wchar_t"), "cpp cc cxx hpp hh hxx ino", "", ""),
        (C("Objective-C", "id self super instancetype", at: 'k'), "m mm", "", "objc"),
        (new()
        {
            Name = "Swift", LineComments = ["//"], BlockComments = Stars, HasNestedComments = true, HasTypes = true, AtWords = 'f', HasDirectives = true,
            Quotes = [ThreeDouble, new("\"", "\"", Hole: ("\\(", ')'))],
            Keywords = Words("actor any as associatedtype async await break case catch class continue convenience default defer deinit do else enum extension fallthrough fileprivate final for func get guard if import in indirect init inout internal is lazy let mutating nonisolated open operator override private protocol public repeat required return self Self set some static struct subscript super switch throw throws try typealias unowned var weak where while"),
            Constants = Words("true false nil"),
        }, "swift", "", ""),
        (new()
        {
            Name = "Dart", LineComments = ["//"], BlockComments = Stars, HasTypes = true, AtWords = 'f',
            Quotes = [ThreeDouble, ThreeSingle, Filled, new("'", "'", Hole: ("${", '}'))],
            Keywords = Words("abstract as assert async await base bool break case catch class const continue covariant default deferred do double dynamic else enum export extends extension external factory final finally for get hide if implements import in int interface is late library mixin new num on operator part required rethrow return sealed set show static super switch sync this throw try typedef var void when while with yield"),
            Constants = Words("true false null"),
        }, "dart", "", ""),
        (new()
        {
            Name = "PHP", LineComments = ["//", "#"], BlockComments = Stars, HasTypes = true, HasVariables = true,
            Quotes = [new("\"", "\"", Lines: true), new("'", "'", Lines: true)],
            Keywords = Words("abstract and array as bool break callable case catch class clone const continue declare default do echo else elseif empty enum extends final finally float fn for foreach function global goto if implements include include_once instanceof insteadof int interface isset list match mixed namespace new or php print private protected public readonly require require_once return self static string switch throw trait try unset use var void while xor yield"),
            Constants = Words("true false null TRUE FALSE NULL"),
        }, "php", "", ""),
        (new()
        {
            Name = "Ruby", LineComments = ["#"], BlockComments = [("=begin", "=end")], HasTypes = true, AtWords = 't', HasRegex = true, HasHereDocs = true,
            Quotes = [new("\"", "\"", Lines: true, Hole: ("#{", '}')), new("'", "'", Lines: true)],
            Keywords = Words("alias and attr_accessor attr_reader attr_writer begin break case class def defined? do else elsif end ensure extend for if in include lambda module next not or private proc protected public raise redo require require_relative rescue retry return self super then undef unless until when while yield"),
            Constants = Words("true false nil"),
        }, "rb rake gemspec", "Gemfile Rakefile Vagrantfile", ""),
        (new()
        {
            Name = "Lua", LineComments = ["--"], BlockComments = [("--[[", "]]")], Quotes = [new("[[", "]]", '\0', Lines: true), Double, Single],
            Keywords = Words("and break do else elseif end for function goto if in local not or repeat return self then until while"), Constants = Words("true false nil"),
        }, "lua", "", ""),
        (new()
        {
            Name = "R", LineComments = ["#"], WordMarks = ".", Quotes = [new("\"", "\"", Lines: true), new("'", "'", Lines: true)],
            Keywords = Words("break else for function if in library next repeat require return while"), Constants = Words("TRUE FALSE NULL NA NaN Inf"),
        }, "r", "", ""),
        (new()
        {
            Name = "Elixir", LineComments = ["#"], HasTypes = true, AtWords = 'f', Quotes = [ThreeDouble, new("\"", "\"", Lines: true, Hole: ("#{", '}')), Single],
            Keywords = Words("after alias and case catch cond def defimpl defmacro defmodule defp defprotocol defstruct do else end fn for if import in not or quote raise receive require rescue super try unless unquote use when with"),
            Constants = Words("true false nil"),
        }, "ex exs", "", ""),
        (new()
        {
            Name = "Haskell", LineComments = ["--"], BlockComments = [("{-", "-}")], HasNestedComments = true, HasTypes = true, HasFunctions = false, Quotes = [Double, Letter],
            Keywords = Words("as case class data deriving do else family forall foreign hiding if import in infix infixl infixr instance let module newtype of qualified then type where"),
        }, "hs", "", ""),
        (new()
        {
            Name = "F#", LineComments = ["//"], BlockComments = [("(*", "*)")], HasNestedComments = true, HasTypes = true, HasDirectives = true,
            Quotes = [ThreeDouble, new("@\"", "\"", '\0', Lines: true, Doubled: true), new("$\"", "\"", Hole: ("{", '}')), Double, Letter],
            Keywords = Words("abstract and as assert async base begin class default delegate do done downcast downto elif else end exception extern finally for fun function global if in inherit inline interface internal lazy let match member module mutable namespace new not of open or override private public rec return seq static struct then to try type upcast use val void when while with yield"),
            Constants = Words("true false null"),
        }, "fs fsx fsi", "", "fsharp"),
        (new()
        {
            Name = "Visual Basic", LineComments = ["'"], HasTypes = false, HasDirectives = true, Quotes = [new("\"", "\"", '\0', Doubled: true)],
            Keywords = Words("AddHandler AddressOf And AndAlso As Async Await Boolean ByRef Byte ByVal Case Catch Class Const Date Decimal Dim Do Double Each Else ElseIf End Enum Event Exit Finally For Friend Function Get Handles If Implements Imports In Inherits Integer Interface Is IsNot Long Loop Me Mod Module MustInherit MustOverride MyBase Namespace New Next Not Object Of On Or OrElse Overridable Overrides Partial Private Property Protected Public ReadOnly Return Select Set Shared Short Single Static Step String Structure Sub Then Throw To Try Using While With WithEvents Xor", ignoreCase: true),
            Constants = Words("True False Nothing", ignoreCase: true),
        }, "vb vbs bas", "", "vbnet"),
        (new()
        {
            Name = "PowerShell", LineComments = ["#"], BlockComments = [("<#", "#>")], HasVariables = true, WordMarks = "-",
            Quotes = [new("@\"", "\"@", '\0', Lines: true), new("@'", "'@", '\0', Lines: true), new("\"", "\"", '`', Lines: true, Hole: ("$(", ')')), DoubledSingle],
            Keywords = Words("begin break catch class continue data do dynamicparam else elseif end enum exit filter finally for foreach function if in param process return switch throw trap try until using while", ignoreCase: true),
        }, "ps1 psm1 psd1", "", "pwsh"),
        (Shell, "sh bash zsh ksh bats", ".bashrc .bash_profile .profile .zshrc PKGBUILD", "console shell-session dash"),
        (new()
        {
            Name = "Batch", LineComments = ["::", "rem ", "REM ", "Rem "], HasFunctions = false, WordMarks = "-", Quotes = [new("\"", "\"", '\0')],
            Keywords = Words("call cd copy del do echo else endlocal errorlevel exist exit for goto if in mkdir move not pause popd pushd rmdir set setlocal shift start", ignoreCase: true),
        }, "bat cmd", "", ""),
        (new()
        {
            Name = "SQL", LineComments = ["--"], BlockComments = Stars, Quotes = [DoubledSingle, new("\"", "\"", '\0')],
            Keywords = Words("add all alter and as asc begin between bigint boolean by cascade case char check column commit constraint create cross database date decimal declare default delete desc distinct drop else end except exists explain foreign from full function grant group having if in index inner insert int integer intersect into is join key left like limit not numeric offset on or order outer over partition primary procedure references replace returning returns right rollback select serial set smallint table temporary text then timestamp to transaction trigger truncate union unique update using uuid values varchar view when where with", ignoreCase: true),
            Constants = Words("true false null", ignoreCase: true),
        }, "sql", "", "postgresql postgres mysql sqlite tsql"),
        (Html, "html htm xhtml", "", ""),
        (new() { Name = "Vue", Grammar = Grammar.Markup, HasTags = true }, "vue", "", ""),
        (new() { Name = "Svelte", Grammar = Grammar.Markup, HasTags = true }, "svelte", "", ""),
        (new() { Name = "Razor", Grammar = Grammar.Markup, HasTags = true, AtWords = 'k', Quotes = CSharpQuotes }, "cshtml razor", "", ""),
        (Xml, "xml xaml axaml csproj fsproj vbproj props targets slnx resx config nuspec wxs wxl plist svg xsd xsl xslt rss manifest appxmanifest pubxml storyboard xib", "", ""),
        (Css, "css", "", ""),
        (new() { Name = "SCSS", Grammar = Grammar.Style, LineComments = ["//"], BlockComments = Stars, Quotes = [Double, Single] }, "scss", "", "sass"),
        (new() { Name = "Less", Grammar = Grammar.Style, LineComments = ["//"], BlockComments = Stars, Quotes = [Double, Single] }, "less", "", ""),
        (Json, "json jsonc json5 webmanifest geojson ipynb", ".prettierrc .eslintrc .babelrc", ""),
        (Yaml, "yml yaml", ".clang-format", ""),
        (Settings("TOML", ["#"], ThreeDouble, ThreeSingle, Double, new("'", "'", '\0')), "toml", "Cargo.lock poetry.lock", ""),
        (Settings("INI", ["#", ";"], new Quote("\"", "\"")), "ini cfg conf env editorconfig gitconfig service socket timer container volume network pod kube quadlet desktop", ".gitmodules .npmrc", "systemd dotenv"),
        (Settings("Properties", ["#", "!"]), "properties", "", ""),
        (new()
        {
            Name = "Dockerfile", LineComments = ["#"], NeedsSpace = true, HasFunctions = false, HasKeywordsFirst = true, HasVariables = true, WordMarks = "-", Quotes = [Double, Single],
            Keywords = Words("add arg cmd copy entrypoint env expose from healthcheck label maintainer onbuild run shell stopsignal user volume workdir", ignoreCase: true),
        }, "dockerfile containerfile", "Dockerfile Containerfile", "docker"),
        (new()
        {
            Name = "Makefile", Grammar = Grammar.Makefile, LineComments = ["#"], HasFunctions = false, WordMarks = "-./", Quotes = [Double, Single],
            Keywords = Words("define else endef endif export ifdef ifeq ifndef ifneq include override"),
        }, "mk mak", "Makefile GNUmakefile", "make"),
        (new()
        {
            Name = "CMake", LineComments = ["#"], Quotes = [new("\"", "\"", Lines: true)], HasVariables = true,
            Keywords = Words("else elseif endforeach endfunction endif endmacro endwhile foreach function if macro return while", ignoreCase: true),
            Constants = Words("ON OFF TRUE FALSE"),
        }, "cmake", "CMakeLists.txt", ""),
        (new()
        {
            Name = "Terraform", LineComments = ["#", "//"], BlockComments = Stars, HasHereDocs = true, WordMarks = "-", Quotes = [Filled],
            Keywords = Words("data dynamic for for_each if in locals module moved output provider resource terraform variable"), Constants = Words("true false null"),
        }, "tf tfvars hcl", "", "hcl"),
        (new()
        {
            Name = "Protobuf", LineComments = ["//"], BlockComments = Stars, HasTypes = true, Quotes = [Double, Single],
            Keywords = Words("bool bytes double enum extend extensions fixed32 fixed64 float import int32 int64 map message oneof option optional package repeated reserved returns rpc service sfixed32 sfixed64 sint32 sint64 stream string syntax uint32 uint64"),
            Constants = Words("true false"),
        }, "proto", "", ""),
        (new()
        {
            Name = "GraphQL", LineComments = ["#"], HasTypes = true, HasVariables = true, AtWords = 'f', Quotes = [ThreeDouble, Double],
            Keywords = Words("directive enum extend fragment implements input interface mutation on query scalar schema subscription type union"), Constants = Words("true false null"),
        }, "graphql gql", "", ""),
        (Markdown, "md markdown", "", ""),
    ];

    public static IReadOnlyList<Language> All { get; } = Table.Select(row => row.Language).ToList();

    private static readonly FrozenDictionary<string, Language> ByEnding = Index(row => row.Endings);
    private static readonly FrozenDictionary<string, Language> ByFileName = Index(row => row.FileNames);
    private static readonly FrozenDictionary<string, Language> ByAlias = Index(row => $"{row.Language.Name.Replace(' ', '-')} {row.Aliases} {row.Endings}");

    // Inside a page.
    internal static Language ForScript => JavaScript;

    internal static Language ForStyle => Css;

    private static FrozenDictionary<string, Language> Index(Func<(Language Language, string Endings, string FileNames, string Aliases), string> names) =>
        Table.SelectMany(row => names(row).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name => (Name: name, row.Language)))
            .DistinctBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(entry => entry.Name, entry => entry.Language, StringComparer.OrdinalIgnoreCase);

    /// <summary>The language of a file, by its name or else by its first line; null if neither tells.</summary>
    public static Language? Of(string fileName, string firstLine)
    {
        // Translations made with Qt end like TypeScript.
        if (firstLine.TrimStart('\uFEFF').StartsWith("<?xml", StringComparison.Ordinal) && Path.GetExtension(fileName) is "" or ".ts" && firstLine.Contains("<?xml", StringComparison.Ordinal))
        {
            return Xml;
        }

        if (ByFileName.GetValueOrDefault(fileName) is { } known)
        {
            return known;
        }

        var dot = fileName.LastIndexOf('.');
        if (dot >= 0 && ByEnding.GetValueOrDefault(fileName[(dot + 1)..]) is { } language)
        {
            return language;
        }

        // Dockerfile.dev
        return dot > 0 && ByFileName.GetValueOrDefault(fileName[..fileName.IndexOf('.')]) is { } family ? family
            : dot < 0 && firstLine.StartsWith("#!", StringComparison.Ordinal) ? OfProgram(firstLine) : null;
    }

    /// <summary>The language that a code block in a text says it is in.</summary>
    public static Language? Named(string name) => ByAlias.GetValueOrDefault(name);

    /// <summary>"#!/usr/bin/env python3" and "#!/bin/sh -e".</summary>
    private static Language? OfProgram(string firstLine)
    {
        var words = firstLine[2..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(word => word[(word.LastIndexOf('/') + 1)..]);
        var program = words.FirstOrDefault(word => word.Length > 0 && word != "env" && word[0] != '-');
        return program is null ? null : Named(program) ?? Named(program.TrimEnd("0123456789.".ToCharArray())) ?? Named(program == "ruby" ? "rb" : "");
    }
}
