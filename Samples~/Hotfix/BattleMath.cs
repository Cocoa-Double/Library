using Cocoa.Lib.Hotfix;

namespace HotfixSample
{
    //== 일부러 넣은 버그: 피해를 빼야 하는데 더합니다. 출시 뒤 PatchTemplates~/HeroFix.cs 패치로 고칩니다.
    public static class BattleMath
    {
        [Hotfixable]
        public static int ApplyDamage(int hp, int damage)
        {
            return hp + damage;
        }
    }

    public sealed class Hero
    {
        //== private 필드도 패치에서 그대로 씁니다(패치 빌더가 접근 통로로 바꿈).
        private int _hp = 100;
        private int _hitCount;

        public int Hp
        {
            get { return _hp; }
        }

        public int HitCount
        {
            get { return _hitCount; }
        }

        [Hotfixable]
        public void TakeHit(int damage)
        {
            _hp = BattleMath.ApplyDamage(_hp, damage);
            _hitCount++;
        }
    }
}
