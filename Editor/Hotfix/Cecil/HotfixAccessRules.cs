using Mono.Cecil;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 패치 어셈블리(InternalsVisibleTo 를 받은 친구 어셈블리)에서 멤버를 직접 쓸 수 있는지의 규칙입니다. 주입기(통로를 만들지)와 패치 빌더(통로로 돌릴지)가 같은 규칙을 씁니다.
    /// </summary>
    public static class HotfixAccessRules
    {
        /// <summary>타입과 바깥 타입이 모두 친구에게 보이는지(public 또는 internal 계열).</summary>
        public static bool IsTypeVisibleToFriend(TypeDefinition type)
        {
            for (TypeDefinition current = type; current != null; current = current.DeclaringType)
            {
                TypeAttributes visibility = current.Attributes & TypeAttributes.VisibilityMask;
                bool visible = visibility == TypeAttributes.Public || visibility == TypeAttributes.NotPublic || visibility == TypeAttributes.NestedPublic
                               || visibility == TypeAttributes.NestedAssembly || visibility == TypeAttributes.NestedFamORAssem;
                if (!visible)
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsMemberVisibleToFriend(FieldDefinition field)
        {
            return field.IsPublic || field.IsAssembly || field.IsFamilyOrAssembly;
        }

        public static bool IsMemberVisibleToFriend(MethodDefinition method)
        {
            return method.IsPublic || method.IsAssembly || method.IsFamilyOrAssembly;
        }

        /// <summary>
        /// 패치가 통로 없이 직접 부를 수 있는지. Mono 는 친구에게 보이면(public·internal 계열) 됩니다. IL2CPP + HybridCLR 는 거기에 더해 public 이거나 제네릭(메서드 자신 또는
        /// 선언 타입·바깥 타입이 제네릭)이어야 합니다. HybridCLR 브리지 생성기(MethodBridge Generator.ProcessMethod)는 private·internal 비제네릭 메서드만 건너뛰고,
        /// 제네릭 인스턴스는 접근 수준과 상관없이 브리지 대상으로 보기 때문입니다.
        /// </summary>
        public static bool IsDirectlyCallable(MethodDefinition method, bool hybridClr)
        {
            if (!IsMemberVisibleToFriend(method))
            {
                return false;
            }

            if (!hybridClr || method.IsPublic || method.HasGenericParameters)
            {
                return true;
            }

            for (TypeDefinition type = method.DeclaringType; type != null; type = type.DeclaringType)
            {
                if (type.HasGenericParameters)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
