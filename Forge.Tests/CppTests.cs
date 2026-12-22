using Forge.Common.Commands;
using Forge.Extensions.Cpp;

namespace Forge.Tests;

public sealed class CppTests : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-cpp-" + Guid.NewGuid().ToString("N"));

	private readonly CppIndex _index = new();

	private const string Header = """
		#pragma once
		#include "base.h"

		#define PLAYER_FLAG (1 << 2)

		class CWeapon;

		// Purpose: The player
		class CPlayer : public CBase
		{
		public:
			DECLARE_CLASS( CPlayer, CBase );

			CPlayer( int id );
			virtual ~CPlayer();

			virtual void Think( void );
			int GetHealth( void ) const { return m_iHealth; }
			CWeapon *GetWeapon( int slot = 0 ) const;
			void Give( CWeapon *weapon );
			void Give( CWeapon *weapon, int count );

			enum State_t { STATE_IDLE = 0, STATE_DEAD };

			CNetworkVar( int, m_iHealth );
			CUtlVector< CWeapon * > m_Weapons;
			Vector m_vecOrigin, m_vecVelocity;
		};

		typedef CUtlVector< CPlayer * > PlayerList_t;
		extern CPlayer *g_pPlayer;
		CPlayer *ToPlayer( CBase *pBase );
		""";

	private const string Base = """
		#ifndef BASE_H
		#define BASE_H

		struct Vector { float x, y, z; float Length() const; };

		template< class T >
		class CUtlVector
		{
		public:
			T& operator[]( int i );
			int AddToTail( const T& src );
			T& Element( int i );
			int Count() const;
		};

		class CBase
		{
		public:
			virtual void Think( void );
			void SetNext( float time );
			const Vector &GetOrigin() const;
		};

		class CWeapon : public CBase
		{
		public:
			void Fire( const Vector &direction );
			CPlayer *GetOwner() const;
		};

		#endif
		""";

	private const string Source = """
		#include "player.h"

		static int s_nCount = 0;

		CPlayer::CPlayer( int id )
			: m_vecOrigin( 0 ), m_vecVelocity( 0 )
		{
		}

		CPlayer::~CPlayer() {}

		void CPlayer::Think( void )
		{
			BaseClass::Think();

			if ( m_iHealth > 0 )
				SetNext( 1.0f );

			for ( int i = 0; i < m_Weapons.Count(); i++ )
			{
				CWeapon *weapon = m_Weapons[i];
				weapon->Fire( GetOrigin() );
				weapon->GetOwner()->Give( weapon, 2 );
				float length = m_vecOrigin.Length();
			}

			CPlayer *weapon = ToPlayer( this );
			weapon->GetHealth();
			auto other = g_pPlayer->GetWeapon();
			other->Fire( m_vecVelocity );
			((CPlayer *)other)->GetWeapon( STATE_DEAD );
			s_nCount |= PLAYER_FLAG;
			PlayerList_t list;
			list[0]->GetWeapon()->Fire( m_vecOrigin );
			static_cast<CWeapon *>( other )->GetOwner();
		}

		CWeapon *CPlayer::GetWeapon( int slot ) const { return m_Weapons[slot]; }

		void CPlayer::Give( CWeapon *weapon ) { Give( weapon, 1 ); }

		void CPlayer::Give( CWeapon *weapon, int count )
		{
		#ifdef DEBUG
			if ( count > 1 ) {
		#else
			if ( count > 2 ) {
		#endif
				s_nCount++;
			}
		}

		CPlayer *ToPlayer( CBase *pBase ) { return (CPlayer *)pBase; }
		""";

	private readonly CppFeatures _features;

	public CppTests() {
		Directory.CreateDirectory(_root);
		File.WriteAllText(Path.Combine(_root, "player.h"), Header);
		File.WriteAllText(Path.Combine(_root, "base.h"), Base);
		File.WriteAllText(Path.Combine(_root, "player.cpp"), Source);
		_index.Start(_root, null);
		_features = new CppFeatures(_index, _index.OpenText);
	}

	public void Dispose() {
		_index.Dispose();
		Directory.Delete(_root, recursive: true);
	}

	private static (int Line, int Column) Find(string text, string context, string word) {
		int at = text.IndexOf(context, StringComparison.Ordinal);
		Assert.True(at >= 0, context);
		at += context.IndexOf(word, StringComparison.Ordinal);
		int start = text.LastIndexOf('\n', at) + 1;
		return (text.AsSpan(0, at).Count('\n') + 1, at - start + 1);
	}

	private async Task Goes(string context, string word, string file, string expected) {
		(int line, int column) = Find(Source, context, word);
		DefinitionResult? result = await _features.DefinitionAsync(Path.Combine(_root, "player.cpp"), line, column + 1);
		HostLocation location = Assert.Single(result?.Locations ?? []);
		Assert.Equal(file, Path.GetFileName(location.Path));
		string found = File.ReadAllLines(location.Path)[location.Line - 1];
		Assert.Contains(expected, found, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("#include \"player.h\"", "player", "player.h", "#pragma once")]
	[InlineData("void CPlayer::Think", "CPlayer", "player.h", "class CPlayer :")]
	[InlineData("void CPlayer::Think", "Think", "player.h", "virtual void Think")]
	[InlineData("CPlayer::~CPlayer", "~CPlayer", "player.h", "~CPlayer();")]
	[InlineData("BaseClass::Think", "Think", "base.h", "virtual void Think")]
	[InlineData("m_iHealth > 0", "m_iHealth", "player.h", "CNetworkVar( int, m_iHealth )")]
	[InlineData("SetNext( 1.0f )", "SetNext", "base.h", "void SetNext")]
	[InlineData("i < m_Weapons", "i", "player.cpp", "for ( int i = 0")]
	[InlineData("m_Weapons.Count()", "Count", "base.h", "int Count()")]
	[InlineData("weapon->Fire( GetOrigin", "weapon", "player.cpp", "CWeapon *weapon = m_Weapons[i]")]
	[InlineData("weapon->Fire( GetOrigin", "Fire", "base.h", "void Fire")]
	[InlineData("weapon->Fire( GetOrigin", "GetOrigin", "base.h", "GetOrigin")]
	[InlineData("->Give( weapon, 2 )", "Give", "player.cpp", "Give( CWeapon *weapon, int count )")]
	[InlineData("m_vecOrigin.Length()", "Length", "base.h", "float Length() const")]
	[InlineData("weapon->GetHealth()", "weapon", "player.cpp", "CPlayer *weapon = ToPlayer")]
	[InlineData("weapon->GetHealth()", "GetHealth", "player.h", "int GetHealth")]
	[InlineData("= ToPlayer( this )", "ToPlayer", "player.cpp", "CPlayer *ToPlayer( CBase *pBase ) {")]
	[InlineData("other->Fire( m_vecVelocity", "Fire", "base.h", "void Fire")]
	[InlineData("other->Fire( m_vecVelocity", "m_vecVelocity", "player.h", "m_vecVelocity")]
	[InlineData("->GetWeapon( STATE_DEAD", "GetWeapon", "player.cpp", "CPlayer::GetWeapon")]
	[InlineData("->GetWeapon( STATE_DEAD", "STATE_DEAD", "player.h", "enum State_t")]
	[InlineData("|= PLAYER_FLAG", "PLAYER_FLAG", "player.h", "#define PLAYER_FLAG")]
	[InlineData("PlayerList_t list", "PlayerList_t", "player.h", "typedef CUtlVector")]
	[InlineData("list[0]->GetWeapon()->Fire", "Fire", "base.h", "void Fire")]
	[InlineData("( other )->GetOwner()", "GetOwner", "base.h", "GetOwner")]
	[InlineData("count > 2", "count", "player.cpp", "CPlayer::Give( CWeapon *weapon, int count )")]
	[InlineData("s_nCount++", "s_nCount", "player.cpp", "static int s_nCount")]
	public Task GoesToDefinition(string context, string word, string file, string expected) => Goes(context, word, file, expected);

	[Fact]
	public async Task HeaderFunctionGoesToItsBody() {
		(int line, int column) = Find(Header, "*GetWeapon( int slot", "GetWeapon");
		DefinitionResult? result = await _features.DefinitionAsync(Path.Combine(_root, "player.h"), line, column);
		Assert.Equal("player.cpp", Path.GetFileName(Assert.Single(result!.Locations).Path));
	}

	[Fact]
	public async Task ReferencesFollowTheOwningType() {
		(int line, int column) = Find(Source, "weapon->Fire( GetOrigin", "Fire");
		Assert.Equal(4, (await _features.ReferencesAsync(Path.Combine(_root, "player.cpp"), line, column)).Count);

		(line, column) = Find(Source, "BaseClass::Think", "Think");
		IReadOnlyList<HostLocation> references = await _features.ReferencesAsync(Path.Combine(_root, "player.cpp"), line, column);
		Assert.Equal(2, references.Count);

		(line, column) = Find(Source, "weapon->GetHealth()", "weapon");
		Assert.Equal(2, (await _features.ReferencesAsync(Path.Combine(_root, "player.cpp"), line, column)).Count);
	}

	[Fact]
	public async Task HoverShowsDeclarationAndComment() {
		(int line, int column) = Find(Source, "void CPlayer::Think", "CPlayer");
		string? hover = await _features.HoverAsync(Path.Combine(_root, "player.cpp"), line, column);
		Assert.Contains("class CPlayer : public CBase", hover, StringComparison.Ordinal);
		Assert.Contains("The player", hover, StringComparison.Ordinal);
	}

	[Fact]
	public async Task UnsavedEditsAreSeen() {
		string path = Path.Combine(_root, "player.cpp");
		string text = Source + "\nvoid Fresh() { CWeapon *mine; mine->Fire( 0 ); }\nvoid Later() { Fresh(); }\n";
		_index.DocumentChanged(path, text);
		(int line, int column) = Find(text, "{ Fresh(); }", "Fresh");
		DefinitionResult? result = await _features.DefinitionAsync(path.Replace('\\', '/'), line, column);
		Assert.Equal(line - 1, Assert.Single(result!.Locations).Line);
	}

	[Fact]
	public async Task OutlineNestsMembers() {
		IReadOnlyList<DocumentSymbol> symbols = await _features.DocumentSymbolsAsync(Path.Combine(_root, "player.h"));
		Assert.Contains(symbols, static symbol => symbol is { Name: "CPlayer", Kind: SymbolKind.Class, Depth: 0 });
		Assert.Contains(symbols, static symbol => symbol is { Name: "Think()", Kind: SymbolKind.Method, Depth: 1 });
	}
}
