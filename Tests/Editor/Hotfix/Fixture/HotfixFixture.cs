using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;

using Cocoa.Lib.Hotfix;

//== 자동 주입(AssemblyWide) 판단 테스트용. Explicit 모드에서는 이 표시만으로는 아무것도 주입하지 않습니다.
[assembly: Hotfixable]

//== 어셈블리·네임스페이스 이름이 Cocoa.Lib.Hotfix 로 시작하면 하드 거부 규칙(핫픽스 기반 코드 자체는 주입 금지)에 걸려 일부러 다른 이름을 씁니다.
namespace HotfixTestFixture
{
    //== 주입 매트릭스 테스트의 대상입니다. 테스트는 이 어셈블리 파일을 읽어 주입한 사본을 이름을 바꿔 Assembly.Load(byte[]) 로 올리고,
    //== 같은 사본 안의 FixturePatches 메서드를 슬롯에 대입해 동작이 바뀌는지 봅니다. 원본 어셈블리 자체는 건드리지 않습니다.

    public static class StaticCalc
    {
        [Hotfixable]
        public static int Add(int a, int b)
        {
            return a + b;
        }

        public static int NotMarked(int a)
        {
            return a;
        }
    }

    public class Counter
    {
        private int _count;
        private static int s_total;

        //== 통로 규칙 테스트용: [NoHotfix] 필드와 금지 이름(Password) 필드에는 통로가 생기지 않아야 하고, volatile 필드는 패치 재작성에서 거부됩니다.
        [NoHotfix]
        private int _guarded = 1;

        private string _password = "secret";
        private volatile int _flag;

        public int Peek()
        {
            return _guarded + _password.Length + _flag;
        }

        public int Count
        {
            get { return _count; }
        }

        public static int Total
        {
            get { return s_total; }
        }

        [Hotfixable]
        public int Increment(int by)
        {
            _count += by;
            s_total += by;
            return _count;
        }

        [Hotfixable]
        public virtual string Describe()
        {
            return "Counter";
        }

        private int Secret(int add)
        {
            return 40 + add;
        }

        public int CallSecret()
        {
            return Secret(2);
        }
    }

    public class FancyCounter : Counter
    {
        [Hotfixable]
        public override string Describe()
        {
            return "Fancy";
        }
    }

    public struct Vec
    {
        public int X;
        private int _y;

        public Vec(int x, int y)
        {
            X = x;
            _y = y;
        }

        //== private 구조체 생성자(패치가 지역 변수에 바로 만들 때 ldloca; 인자; call .ctor 로 컴파일됨).
        private Vec(int v, bool twice)
        {
            X = twice ? v * 2 : v;
            _y = v;
        }

        public int Y
        {
            get { return _y; }
        }

        [Hotfixable]
        public int Sum()
        {
            return X + _y;
        }

        [Hotfixable]
        public void Scale(int k)
        {
            X *= k;
            _y *= k;
        }
    }

    public static class RefOut
    {
        [Hotfixable]
        public static bool TryParse(string text, out int value)
        {
            return int.TryParse(text, out value);
        }

        [Hotfixable]
        public static void Swap(ref int a, ref int b)
        {
            int t = a;
            a = b;
            b = t;
        }

        [Hotfixable]
        public static int ReadIn(in Vec v)
        {
            return v.X;
        }
    }

    public static class Flow
    {
        public static int FinallyCount;

        [Hotfixable]
        public static int TryFinally(int x)
        {
            int result = 0;
            try
            {
                if (x > 0)
                {
                    return x * 2;
                }

                result = -1;
            }
            finally
            {
                FinallyCount++;
            }

            return result;
        }

        [Hotfixable]
        public static int LoopFromStart(int n)
        {
            //== 본문 첫 명령어로 되돌아오는 분기가 있는 경우(주입 분기 뒤의 원래 첫 명령어를 가리켜야 함).
            int sum = 0;
        again:
            sum += n;
            n--;
            if (n > 0)
            {
                goto again;
            }

            return sum;
        }
    }

    public class AsyncHost
    {
        [Hotfixable]
        public async Task<int> ComputeAsync(int x)
        {
            await Task.Delay(1);
            return x + 1;
        }

        [Hotfixable]
        public IEnumerator Steps(int n)
        {
            for (int i = 0; i < n; i++)
            {
                yield return i;
            }
        }
    }

    public static class ManyArgs
    {
        [Hotfixable]
        public static int Sum17(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17)
        {
            return a1 + a2 + a3 + a4 + a5 + a6 + a7 + a8 + a9 + a10 + a11 + a12 + a13 + a14 + a15 + a16 + a17;
        }
    }

    public class PropHost
    {
        private int _hp = 10;

        [Hotfixable]
        public int Hp
        {
            get { return _hp; }
            set { _hp = value; }
        }
    }

    public class Outer
    {
        //== private 중첩 열거형·델리게이트: 접근 통로 클래스를 만들면 안 되는 타입입니다.
        private enum Mode
        {
            A,
            B
        }

        private delegate int Op(int x);

        private sealed class Hidden
        {
            private int _value = 5;

            public int Get()
            {
                return _value;
            }
        }

        [Hotfixable]
        public int UseHidden()
        {
            return new Hidden().Get();
        }
    }

    //== 제네릭 인터페이스의 명시적 구현. 메서드 이름에 '<' 가 들어가지만 컴파일러가 만든 것이 아니라 주입 대상입니다.
    public sealed class Sorter : IComparer<int>
    {
        [Hotfixable]
        int IComparer<int>.Compare(int a, int b)
        {
            return a.CompareTo(b);
        }
    }

    //== 자동 주입 테스트용 Burst 표시. 주입기는 속성 이름(BurstCompileAttribute)으로 판단하므로 Burst 패키지 없이 같은 이름을 씁니다.
    [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct | System.AttributeTargets.Method)]
    public sealed class BurstCompileAttribute : System.Attribute
    {
    }

    [BurstCompile]
    public static class BurstJob
    {
        public static int Run(int x)
        {
            return BurstMath.Twice(x) + 1;
        }
    }

    //== Burst 잡이 부르는 일반 정적 메서드(Inner 는 Twice 를 거쳐 전이적으로 불림). 자동 주입에서 빠져야 합니다.
    public static class BurstMath
    {
        public static int Twice(int x)
        {
            return Inner(x) * 2 + x % 7;
        }

        public static int Inner(int x)
        {
            return x + x / 3 - 1 + x % 5;
        }

        public static int NotFromBurst(int x)
        {
            return x * 3 + x / 7 - 2 + x % 11;
        }
    }

    //== Burst 잡이 제네릭으로 넘긴 구조체(명시적 인터페이스 구현 포함)와 제약 호출(constrained.)로 부르는 구조체. 호출 그래프에 직접 나오지 않아도 Burst 가 함께 컴파일합니다.
    [BurstCompile]
    public struct BurstSortJob
    {
        public int Execute()
        {
            BurstUnitData[] units = new BurstUnitData[1];
            return BurstSort.First(new int[] { 1, 2 }, new BurstCmp()) + Run(new BurstOp()) + units[0].Damage(3);
        }

        private static int Run<T>(T op) where T : struct, IBurstOp
        {
            return op.Do(3);
        }
    }

    //== Burst 잡이 실제로 부르는 것은 Damage 뿐입니다. 관리 클래스를 받는 ApplyTo 와 그 뒤(BurstUnit.TakeDamage, BurstHud.Refresh), ToString 은 Burst 와 무관해 주입 대상입니다.
    public struct BurstUnitData
    {
        public int Hp;
        public int Atk;

        public int Damage(int def)
        {
            int r = Atk - def;
            return r < 0 ? 0 : r + Hp % 3;
        }

        public void ApplyTo(BurstUnit unit)
        {
            unit.TakeDamage(Atk + Hp % 5);
        }

        public override string ToString()
        {
            return "Unit " + Hp + " / " + Atk;
        }
    }

    public class BurstUnit
    {
        public int Hp;

        public void TakeDamage(int damage)
        {
            Hp -= damage + Hp % 7;
            BurstHud.Refresh(this);
        }
    }

    public static class BurstHud
    {
        public static int Last;

        public static void Refresh(BurstUnit unit)
        {
            Last = unit.Hp * 2 + unit.Hp % 3;
        }
    }

    public interface IBurstOp
    {
        int Do(int x);
    }

    public struct BurstCmp : IComparer<int>
    {
        int IComparer<int>.Compare(int a, int b)
        {
            int r = a - b;
            return r * 2 + a % 7 - b % 3;
        }
    }

    public struct BurstOp : IBurstOp
    {
        public int Do(int x)
        {
            int r = x * 3;
            return r * 2 + x % 7;
        }
    }

    public static class BurstSort
    {
        public static int First<T, TComparer>(T[] items, TComparer comparer) where TComparer : struct, IComparer<T>
        {
            return comparer.Compare(items[0], items[1]);
        }
    }

    public static class Excluded
    {
        [Hotfixable]
        public static T Generic<T>(T value)
        {
            return value;
        }

        [Hotfixable]
        [NoHotfix]
        public static int OptedOut()
        {
            return 1;
        }
    }

    public class Gen<T>
    {
        [Hotfixable]
        public T Identity(T value)
        {
            return value;
        }
    }

    public class PaymentService
    {
        [Hotfixable]
        public int Charge()
        {
            return 1;
        }
    }

    [Hotfixable]
    public class WholeClass
    {
        private readonly int _seed;

        public WholeClass(int seed)
        {
            _seed = seed;
        }

        public int Twice()
        {
            return _seed * 2;
        }

        [NoHotfix]
        public int Thrice()
        {
            return _seed * 3;
        }

        //== 타입 단위 [Hotfixable] 이라 주입되고, 통로 범위 Auto 에서도 메서드 통로가 생깁니다.
        private int Bonus(int x)
        {
            return _seed + x;
        }
    }

    //== 주입한 메서드가 없는 타입. private 멤버에 접근 통로가 생기지 않아야 합니다.
    public class Plain
    {
        private int _hidden = 3;

        //== 자동 주입(AssemblyWide)에서 빠져야 하는 자동 프로퍼티.
        public int AutoProp { get; set; }

        public int Peek()
        {
            return _hidden;
        }
    }

    //== 제네릭 타입의 공개 멤버(서명에 T 가 있는 것). 패치가 Holder<int>.Instance 처럼 부를 때 재작성기가 기준 빌드의 정의를 찾아야 합니다. 주입 대상 수가 바뀌지 않게 [NoHotfix].
    [NoHotfix]
    public class Holder<T>
    {
        private static T s_instance;

        public T Last;

        public static T Instance
        {
            get { return s_instance; }
        }

        public static void Set(T value)
        {
            s_instance = value;
        }

        public static U Echo<U>(T first, U second)
        {
            return second;
        }
    }

    //== 슬롯에 대입할 패치 메서드들. 주입에서 빠지도록 [NoHotfix] 입니다.
    [NoHotfix]
    public static class FixturePatches
    {
        public static int Add(int a, int b)
        {
            return a * b;
        }

        public static int Increment(Counter self, int by)
        {
            return -by;
        }

        public static string DescribeFancy(FancyCounter self)
        {
            return "patched:" + self.Count;
        }

        public static int VecSum(ref Vec self)
        {
            return 1000 + self.X;
        }

        public static void VecScale(ref Vec self, int k)
        {
            self.X = -k;
        }

        public static bool TryParse(string text, out int value)
        {
            value = 7;
            return true;
        }

        public static void Swap(ref int a, ref int b)
        {
            a = 100;
            b = 200;
        }

        public static int ReadIn(ref Vec v)
        {
            return -v.X;
        }

        //== in 매개변수를 값으로 컴파일하는 컴파일러(mcs)용. Roslyn 은 in 을 ref + IsReadOnly 로 컴파일해 위의 ref 판을 씁니다.
        public static int ReadInByValue(Vec v)
        {
            return -v.X;
        }

        public static int TryFinally(int x)
        {
            return 555;
        }

        public static int LoopFromStart(int n)
        {
            return -n;
        }

        public static Task<int> ComputeAsync(AsyncHost self, int x)
        {
            return Task.FromResult(-x);
        }

        public static IEnumerator Steps(AsyncHost self, int n)
        {
            yield return "patched";
        }

        public static int Sum17(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17)
        {
            return -a17;
        }

        public static int GetHp(PropHost self)
        {
            return 99;
        }

        public static int Twice(WholeClass self)
        {
            return 0;
        }
    }
}
