using Cocoa.Lib.Hotfix;
using HotfixSample;
using UnityEngine;

//== 이 파일을 프로젝트 루트의 HotfixPatches/ 폴더(설정의 패치 소스 폴더)에 복사한 뒤 메뉴 Cocoa/Lib/Hotfix/패치 빌드 로 만듭니다.
//== 패치 소스 폴더는 Assets 밖이라 게임 코드로 컴파일되지 않고, 패치 빌더만 기준 빌드의 DLL 을 참조해 컴파일합니다.
public static class HeroFix
{
    //== 정적 메서드 패치: 시그니처는 원본과 같습니다. UnityEngine API(Mathf, Debug)도 평범하게 씁니다.
    [HotfixPatch(typeof(BattleMath), nameof(BattleMath.ApplyDamage))]
    private static int ApplyDamage(int hp, int damage)
    {
        int result = Mathf.Max(0, hp - damage);
        Debug.Log($"[HeroFix] ApplyDamage({hp}, {damage}) = {result}");
        return result;
    }

    //== 인스턴스 메서드 패치: 첫 인자가 self 입니다. private 필드(_hp, _hitCount)도 평범하게 씁니다.
    [HotfixPatch(typeof(Hero), nameof(Hero.TakeHit))]
    private static void TakeHit(Hero self, int damage)
    {
        self._hp = BattleMath.ApplyDamage(self._hp, damage);
        self._hitCount++;
    }
}
